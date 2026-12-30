using System.Text.Json;
using Microsoft.Data.Sqlite;
using SmartInbox.Models;

namespace SmartInbox.Services;

public class DatabaseService : IDatabaseService
{
    private readonly string _connectionString;
    public string UploadsPath { get; }

    public DatabaseService(IWebHostEnvironment env)
    {
        var dataDir = Path.Combine(env.ContentRootPath, "data");
        UploadsPath = Path.Combine(dataDir, "uploads");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(UploadsPath);

        var dbPath = Path.Combine(dataDir, "inbox.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true
        }.ToString();

        Initialize();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void Initialize()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;

            CREATE TABLE IF NOT EXISTS items (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                content TEXT NOT NULL DEFAULT '',
                item_type TEXT NOT NULL DEFAULT 'text',
                ai_summary TEXT,
                source_urls TEXT NOT NULL DEFAULT '[]',
                embedding BLOB,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                is_pinned INTEGER NOT NULL DEFAULT 0,
                status TEXT NOT NULL DEFAULT 'pending',
                status_error TEXT
            );

            CREATE TABLE IF NOT EXISTS attachments (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                item_id INTEGER NOT NULL,
                original_name TEXT NOT NULL,
                stored_name TEXT NOT NULL,
                content_type TEXT NOT NULL,
                size_bytes INTEGER NOT NULL,
                extracted_text TEXT,
                FOREIGN KEY (item_id) REFERENCES items(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_items_created_at ON items(created_at DESC);
            CREATE INDEX IF NOT EXISTS idx_attachments_item_id ON attachments(item_id);
            """;
        cmd.ExecuteNonQuery();

        // Migrate existing databases cleanly
        var existingCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var infoCmd = conn.CreateCommand())
        {
            infoCmd.CommandText = "PRAGMA table_info(items);";
            using var reader = infoCmd.ExecuteReader();
            while (reader.Read())
            {
                existingCols.Add(reader.GetString(1));
            }
        }

        if (!existingCols.Contains("updated_at"))
        {
            ExecNonQuery(conn, "ALTER TABLE items ADD COLUMN updated_at TEXT;");
            ExecNonQuery(conn, "UPDATE items SET updated_at = created_at WHERE updated_at IS NULL OR updated_at = '';");
        }

        if (!existingCols.Contains("is_pinned"))
        {
            ExecNonQuery(conn, "ALTER TABLE items ADD COLUMN is_pinned INTEGER NOT NULL DEFAULT 0;");
        }

        if (!existingCols.Contains("status"))
        {
            ExecNonQuery(conn, "ALTER TABLE items ADD COLUMN status TEXT NOT NULL DEFAULT 'pending';");
            ExecNonQuery(conn, "UPDATE items SET status = 'indexed' WHERE embedding IS NOT NULL;");
        }

        if (!existingCols.Contains("status_error"))
        {
            ExecNonQuery(conn, "ALTER TABLE items ADD COLUMN status_error TEXT;");
        }

        ExecNonQuery(conn, "CREATE INDEX IF NOT EXISTS idx_items_updated_at ON items(updated_at DESC);");
        ExecNonQuery(conn, "CREATE INDEX IF NOT EXISTS idx_items_pinned ON items(is_pinned DESC);");
        ExecNonQuery(conn, "CREATE INDEX IF NOT EXISTS idx_items_status ON items(status);");
    }

    private static void ExecNonQuery(SqliteConnection conn, string sql)
    {
        using var c = conn.CreateCommand();
        c.CommandText = sql;
        c.ExecuteNonQuery();
    }

    public async Task<long> CreateItemAsync(
        string content,
        string itemType,
        string? aiSummary,
        List<string> sourceUrls,
        float[]? embedding,
        string status,
        string? statusError,
        List<(string OriginalName, string StoredName, string ContentType, long SizeBytes, string? ExtractedText)> attachments)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        var now = DateTime.UtcNow.ToString("O");

        long itemId;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO items (content, item_type, ai_summary, source_urls, embedding, created_at, updated_at, is_pinned, status, status_error)
                VALUES ($content, $itemType, $aiSummary, $sourceUrls, $embedding, $createdAt, $updatedAt, 0, $status, $statusError);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$content", content);
            cmd.Parameters.AddWithValue("$itemType", itemType);
            cmd.Parameters.AddWithValue("$aiSummary", (object?)aiSummary ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sourceUrls", JsonSerializer.Serialize(sourceUrls));
            cmd.Parameters.AddWithValue("$embedding", embedding is null ? DBNull.Value : FloatsToBytes(embedding));
            cmd.Parameters.AddWithValue("$createdAt", now);
            cmd.Parameters.AddWithValue("$updatedAt", now);
            cmd.Parameters.AddWithValue("$status", status);
            cmd.Parameters.AddWithValue("$statusError", (object?)statusError ?? DBNull.Value);
            itemId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }

        foreach (var att in attachments)
        {
            using var attCmd = conn.CreateCommand();
            attCmd.Transaction = tx;
            attCmd.CommandText = """
                INSERT INTO attachments (item_id, original_name, stored_name, content_type, size_bytes, extracted_text)
                VALUES ($itemId, $orig, $stored, $type, $size, $extracted);
                """;
            attCmd.Parameters.AddWithValue("$itemId", itemId);
            attCmd.Parameters.AddWithValue("$orig", att.OriginalName);
            attCmd.Parameters.AddWithValue("$stored", att.StoredName);
            attCmd.Parameters.AddWithValue("$type", att.ContentType);
            attCmd.Parameters.AddWithValue("$size", att.SizeBytes);
            attCmd.Parameters.AddWithValue("$extracted", (object?)att.ExtractedText ?? DBNull.Value);
            await attCmd.ExecuteNonQueryAsync();
        }

        tx.Commit();
        return itemId;
    }

    public async Task<bool> UpdateItemContentAsync(
        long id,
        string content,
        List<string> sourceUrls,
        string itemType,
        bool? isPinned = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        var now = DateTime.UtcNow.ToString("O");

        if (isPinned.HasValue)
        {
            cmd.CommandText = """
                UPDATE items
                SET content = $content,
                    source_urls = $sourceUrls,
                    item_type = $itemType,
                    is_pinned = $isPinned,
                    updated_at = $updatedAt,
                    embedding = NULL,
                    status = 'pending',
                    status_error = NULL
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$isPinned", isPinned.Value ? 1 : 0);
        }
        else
        {
            cmd.CommandText = """
                UPDATE items
                SET content = $content,
                    source_urls = $sourceUrls,
                    item_type = $itemType,
                    updated_at = $updatedAt,
                    embedding = NULL,
                    status = 'pending',
                    status_error = NULL
                WHERE id = $id;
                """;
        }

        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$content", content);
        cmd.Parameters.AddWithValue("$sourceUrls", JsonSerializer.Serialize(sourceUrls));
        cmd.Parameters.AddWithValue("$itemType", itemType);
        cmd.Parameters.AddWithValue("$updatedAt", now);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<bool> SetItemPinnedAsync(long id, bool isPinned)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE items SET is_pinned = $pinned WHERE id = $id;";
        cmd.Parameters.AddWithValue("$pinned", isPinned ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", id);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<bool> SetItemStatusAsync(long id, string status, string? error = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE items SET status = $status, status_error = $error WHERE id = $id;";
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", id);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<InboxItemDto?> GetItemAsync(long id)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, content, item_type, ai_summary, source_urls, embedding IS NOT NULL,
                   created_at, updated_at, is_pinned, status, status_error
            FROM items
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);

        InboxItemDto? item = null;
        using (var reader = await cmd.ExecuteReaderAsync())
        {
            if (await reader.ReadAsync())
            {
                item = ReadItemDto(reader);
            }
        }

        if (item is null) return null;

        var attachments = await GetAttachmentsForItemsAsync(conn, new[] { item.Id });
        if (attachments.TryGetValue(item.Id, out var list))
        {
            item.Attachments = list;
        }
        return item;
    }

    public async Task<List<InboxItemDto>> GetItemsAsync(string? filter = null, string? sort = "created_desc", int limit = 500)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        var orderBy = sort?.ToLowerInvariant() switch
        {
            "created_asc" => "i.is_pinned DESC, i.created_at ASC, i.id ASC",
            "updated_desc" => "i.is_pinned DESC, COALESCE(i.updated_at, i.created_at) DESC, i.id DESC",
            "updated_asc" => "i.is_pinned DESC, COALESCE(i.updated_at, i.created_at) ASC, i.id ASC",
            "name_asc" => "i.is_pinned DESC, LOWER(TRIM(i.content)) ASC, i.id DESC",
            "name_desc" => "i.is_pinned DESC, LOWER(TRIM(i.content)) DESC, i.id DESC",
            _ => "i.is_pinned DESC, i.created_at DESC, i.id DESC"
        };

        if (string.IsNullOrWhiteSpace(filter))
        {
            cmd.CommandText = $"""
                SELECT i.id, i.content, i.item_type, i.ai_summary, i.source_urls, i.embedding IS NOT NULL,
                       i.created_at, COALESCE(i.updated_at, i.created_at), i.is_pinned, i.status, i.status_error
                FROM items i
                ORDER BY {orderBy}
                LIMIT $limit;
                """;
        }
        else
        {
            cmd.CommandText = $"""
                SELECT DISTINCT i.id, i.content, i.item_type, i.ai_summary, i.source_urls, i.embedding IS NOT NULL,
                       i.created_at, COALESCE(i.updated_at, i.created_at), i.is_pinned, i.status, i.status_error
                FROM items i
                LEFT JOIN attachments a ON a.item_id = i.id
                WHERE i.content LIKE $q
                   OR COALESCE(i.ai_summary, '') LIKE $q
                   OR COALESCE(a.original_name, '') LIKE $q
                   OR COALESCE(a.extracted_text, '') LIKE $q
                ORDER BY {orderBy}
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$q", $"%{filter.Trim()}%");
        }
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));

        var items = new List<InboxItemDto>();
        using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                items.Add(ReadItemDto(reader));
            }
        }

        if (items.Count > 0)
        {
            var attMap = await GetAttachmentsForItemsAsync(conn, items.Select(i => i.Id));
            foreach (var item in items)
            {
                if (attMap.TryGetValue(item.Id, out var list))
                {
                    item.Attachments = list;
                }
            }
        }

        return items;
    }

    public async Task<List<StoredItemRecord>> GetAllForSearchAsync()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, content, item_type, ai_summary, source_urls, embedding,
                   created_at, COALESCE(updated_at, created_at), is_pinned, status, status_error
            FROM items
            ORDER BY is_pinned DESC, created_at DESC, id DESC;
            """;

        var records = new List<StoredItemRecord>();
        using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                byte[]? embBytes = reader.IsDBNull(5) ? null : (byte[])reader[5];
                var dto = new InboxItemDto
                {
                    Id = reader.GetInt64(0),
                    Content = reader.GetString(1),
                    ItemType = reader.GetString(2),
                    AiSummary = reader.IsDBNull(3) ? null : reader.GetString(3),
                    SourceUrls = DeserializeUrls(reader.GetString(4)),
                    HasEmbedding = embBytes is not null && embBytes.Length > 0,
                    CreatedAt = reader.GetString(6),
                    UpdatedAt = reader.GetString(7),
                    IsPinned = reader.GetInt64(8) != 0,
                    Status = reader.GetString(9),
                    StatusError = reader.IsDBNull(10) ? null : reader.GetString(10)
                };
                records.Add(new StoredItemRecord
                {
                    Item = dto,
                    Embedding = embBytes is not null ? BytesToFloats(embBytes) : null
                });
            }
        }

        if (records.Count > 0)
        {
            var attMap = await GetAttachmentsForItemsAsync(conn, records.Select(r => r.Item.Id));
            foreach (var r in records)
            {
                if (attMap.TryGetValue(r.Item.Id, out var list))
                {
                    r.Item.Attachments = list;
                }
            }
        }

        return records;
    }

    public async Task<List<long>> GetPendingOrFailedItemIdsAsync()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM items WHERE status IN ('pending', 'failed') ORDER BY id ASC;";
        var ids = new List<long>();
        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetInt64(0));
        }
        return ids;
    }

    public async Task UpdateItemEmbeddingAsync(long id, float[] embedding)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE items SET embedding = $emb WHERE id = $id;";
        cmd.Parameters.AddWithValue("$emb", FloatsToBytes(embedding));
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task UpdateItemSummaryAsync(long id, string summary)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE items SET ai_summary = $summary WHERE id = $id;";
        cmd.Parameters.AddWithValue("$summary", summary);
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task UpdateAttachmentExtractedTextAsync(long attachmentId, string text)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE attachments SET extracted_text = $text WHERE id = $id;";
        cmd.Parameters.AddWithValue("$text", text);
        cmd.Parameters.AddWithValue("$id", attachmentId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<List<string>> DeleteItemAndReturnStoredFilesAsync(long id)
    {
        using var conn = OpenConnection();
        var storedNames = new List<string>();
        using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.CommandText = "SELECT stored_name FROM attachments WHERE item_id = $id;";
            selectCmd.Parameters.AddWithValue("$id", id);
            using var reader = await selectCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                storedNames.Add(reader.GetString(0));
            }
        }

        using (var delCmd = conn.CreateCommand())
        {
            delCmd.CommandText = "DELETE FROM items WHERE id = $id;";
            delCmd.Parameters.AddWithValue("$id", id);
            var deleted = await delCmd.ExecuteNonQueryAsync();
            return deleted > 0 ? storedNames : new List<string>();
        }
    }

    public async Task<bool> DeleteItemAsync(long id)
    {
        var files = await DeleteItemAndReturnStoredFilesAsync(id);
        foreach (var name in files)
        {
            var path = Path.Combine(UploadsPath, name);
            if (File.Exists(path))
            {
                try { File.Delete(path); } catch { /* ignore */ }
            }
        }
        return files.Count > 0;
    }

    public async Task<AttachmentFileInfo?> GetAttachmentFileAsync(long attachmentId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, original_name, stored_name, content_type
            FROM attachments
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", attachmentId);
        using var reader = await cmd.ExecuteReaderAsync();
        if (await reader.ReadAsync())
        {
            return new AttachmentFileInfo
            {
                Id = reader.GetInt64(0),
                OriginalName = reader.GetString(1),
                StoredName = reader.GetString(2),
                ContentType = reader.GetString(3)
            };
        }
        return null;
    }

    public string? GetSetting(string key)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        var result = cmd.ExecuteScalar();
        return result is null || result == DBNull.Value ? null : Convert.ToString(result);
    }

    public void SetSetting(string key, string value)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO settings (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }

    public void DeleteSetting(string key)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM settings WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.ExecuteNonQuery();
    }

    public (int TotalItems, int EmbeddedItems, int PendingItems, int FailedItems, int TotalAttachments) GetStats()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM items),
                (SELECT COUNT(*) FROM items WHERE embedding IS NOT NULL),
                (SELECT COUNT(*) FROM items WHERE status = 'pending'),
                (SELECT COUNT(*) FROM items WHERE status = 'failed'),
                (SELECT COUNT(*) FROM attachments);
            """;
        using var reader = cmd.ExecuteReader();
        if (reader.Read())
        {
            return (
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetInt32(4));
        }
        return (0, 0, 0, 0, 0);
    }

    private static async Task<Dictionary<long, List<AttachmentDto>>> GetAttachmentsForItemsAsync(
        SqliteConnection conn, IEnumerable<long> itemIds)
    {
        var ids = itemIds.Distinct().ToList();
        var map = new Dictionary<long, List<AttachmentDto>>();
        if (ids.Count == 0) return map;

        using var cmd = conn.CreateCommand();
        var placeholders = new List<string>(ids.Count);
        for (var i = 0; i < ids.Count; i++)
        {
            var p = $"$id{i}";
            placeholders.Add(p);
            cmd.Parameters.AddWithValue(p, ids[i]);
        }

        cmd.CommandText = $"""
            SELECT id, item_id, original_name, content_type, size_bytes, extracted_text
            FROM attachments
            WHERE item_id IN ({string.Join(",", placeholders)})
            ORDER BY id ASC;
            """;

        using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var dto = new AttachmentDto
            {
                Id = reader.GetInt64(0),
                ItemId = reader.GetInt64(1),
                OriginalName = reader.GetString(2),
                ContentType = reader.GetString(3),
                SizeBytes = reader.GetInt64(4),
                ExtractedText = reader.IsDBNull(5) ? null : reader.GetString(5)
            };
            if (!map.TryGetValue(dto.ItemId, out var list))
            {
                list = new List<AttachmentDto>();
                map[dto.ItemId] = list;
            }
            list.Add(dto);
        }

        return map;
    }

    private static InboxItemDto ReadItemDto(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Content = reader.GetString(1),
        ItemType = reader.GetString(2),
        AiSummary = reader.IsDBNull(3) ? null : reader.GetString(3),
        SourceUrls = DeserializeUrls(reader.GetString(4)),
        HasEmbedding = !reader.IsDBNull(5) && reader.GetBoolean(5),
        CreatedAt = reader.GetString(6),
        UpdatedAt = reader.GetString(7),
        IsPinned = reader.GetInt64(8) != 0,
        Status = reader.GetString(9),
        StatusError = reader.IsDBNull(10) ? null : reader.GetString(10)
    };

    private static List<string> DeserializeUrls(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
        }
        catch
        {
            return new List<string>();
        }
    }

    private static byte[] FloatsToBytes(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static float[] BytesToFloats(byte[] bytes)
    {
        var floats = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, floats, 0, bytes.Length);
        return floats;
    }
}
