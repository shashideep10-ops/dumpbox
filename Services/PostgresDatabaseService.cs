using System.Text.Json;
using Npgsql;
using SmartInbox.Models;

namespace SmartInbox.Services;

public class PostgresDatabaseService : IDatabaseService
{
    private readonly string _connectionString;

    public PostgresDatabaseService(string rawConnectionString)
    {
        _connectionString = NormalizeConnectionString(rawConnectionString);
        Initialize();
    }

    private static string NormalizeConnectionString(string raw)
    {
        var trimmed = raw.Trim();
        // Strip accidental surrounding quotes
        if ((trimmed.StartsWith('"') && trimmed.EndsWith('"')) ||
            (trimmed.StartsWith('\'') && trimmed.EndsWith('\'')))
        {
            trimmed = trimmed[1..^1].Trim();
        }

        string? rest = null;
        if (trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            rest = trimmed["postgresql://".Length..];
        else if (trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase))
            rest = trimmed["postgres://".Length..];

        if (rest is null)
            return trimmed;

        // Remove optional query string (?sslmode=...)
        var qIdx = rest.IndexOf('?');
        if (qIdx >= 0) rest = rest[..qIdx];

        // Use the LAST '@' so passwords containing '@' work without URL-encoding
        var atIdx = rest.LastIndexOf('@');
        if (atIdx < 0)
            throw new FormatException("DATABASE_URL is missing '@' between credentials and host.");

        var userInfo = rest[..atIdx];
        var hostPart = rest[(atIdx + 1)..];

        var colonIdx = userInfo.IndexOf(':');
        var username = colonIdx >= 0 ? userInfo[..colonIdx] : userInfo;
        var password = colonIdx >= 0 ? userInfo[(colonIdx + 1)..] : string.Empty;

        // Decode percent-encoding only if valid (handles both raw & URL-encoded passwords)
        username = SafeUnescape(username);
        password = SafeUnescape(password);

        // Strip accidental square brackets around password like [MyPass]
        if (password.Length >= 2 && password.StartsWith('[') && password.EndsWith(']'))
        {
            password = password[1..^1];
        }

        var slashIdx = hostPart.IndexOf('/');
        var hostAndPort = slashIdx >= 0 ? hostPart[..slashIdx] : hostPart;
        var database = slashIdx >= 0 ? hostPart[(slashIdx + 1)..].TrimStart('/') : "postgres";
        if (string.IsNullOrWhiteSpace(database)) database = "postgres";

        var portIdx = hostAndPort.LastIndexOf(':');
        var host = portIdx >= 0 ? hostAndPort[..portIdx] : hostAndPort;
        var port = 5432;
        if (portIdx >= 0 && int.TryParse(hostAndPort[(portIdx + 1)..], out var parsedPort) && parsedPort > 0)
        {
            port = parsedPort;
        }

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = port,
            Username = username,
            Password = password,
            Database = database,
            SslMode = SslMode.Require,
            Pooling = true
        };
        return builder.ConnectionString;
    }

    private static string SafeUnescape(string value)
    {
        try { return Uri.UnescapeDataString(value); }
        catch { return value; }
    }

    private NpgsqlConnection OpenConnection()
    {
        var conn = new NpgsqlConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void Initialize()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS items (
                id BIGSERIAL PRIMARY KEY,
                content TEXT NOT NULL DEFAULT '',
                item_type TEXT NOT NULL DEFAULT 'text',
                ai_summary TEXT,
                source_urls TEXT NOT NULL DEFAULT '[]',
                embedding BYTEA,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                is_pinned BOOLEAN NOT NULL DEFAULT FALSE,
                status TEXT NOT NULL DEFAULT 'pending',
                status_error TEXT
            );

            CREATE TABLE IF NOT EXISTS attachments (
                id BIGSERIAL PRIMARY KEY,
                item_id BIGINT NOT NULL REFERENCES items(id) ON DELETE CASCADE,
                original_name TEXT NOT NULL,
                stored_name TEXT NOT NULL,
                content_type TEXT NOT NULL,
                size_bytes BIGINT NOT NULL,
                extracted_text TEXT
            );

            CREATE TABLE IF NOT EXISTS settings (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_items_created_at ON items(created_at DESC);
            CREATE INDEX IF NOT EXISTS idx_items_updated_at ON items(updated_at DESC);
            CREATE INDEX IF NOT EXISTS idx_items_pinned ON items(is_pinned DESC);
            CREATE INDEX IF NOT EXISTS idx_items_status ON items(status);
            CREATE INDEX IF NOT EXISTS idx_attachments_item_id ON attachments(item_id);
            """;
        cmd.ExecuteNonQuery();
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
        await using var conn = OpenConnection();
        await using var tx = await conn.BeginTransactionAsync();
        var now = DateTime.UtcNow.ToString("O");

        long itemId;
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO items (content, item_type, ai_summary, source_urls, embedding, created_at, updated_at, is_pinned, status, status_error)
                VALUES (@content, @itemType, @aiSummary, @sourceUrls, @embedding, @createdAt, @updatedAt, FALSE, @status, @statusError)
                RETURNING id;
                """;
            cmd.Parameters.AddWithValue("@content", content);
            cmd.Parameters.AddWithValue("@itemType", itemType);
            cmd.Parameters.AddWithValue("@aiSummary", (object?)aiSummary ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@sourceUrls", JsonSerializer.Serialize(sourceUrls));
            cmd.Parameters.AddWithValue("@embedding", embedding is null ? DBNull.Value : FloatsToBytes(embedding));
            cmd.Parameters.AddWithValue("@createdAt", now);
            cmd.Parameters.AddWithValue("@updatedAt", now);
            cmd.Parameters.AddWithValue("@status", status);
            cmd.Parameters.AddWithValue("@statusError", (object?)statusError ?? DBNull.Value);
            itemId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }

        foreach (var att in attachments)
        {
            await using var attCmd = conn.CreateCommand();
            attCmd.Transaction = tx;
            attCmd.CommandText = """
                INSERT INTO attachments (item_id, original_name, stored_name, content_type, size_bytes, extracted_text)
                VALUES (@itemId, @orig, @stored, @type, @size, @extracted);
                """;
            attCmd.Parameters.AddWithValue("@itemId", itemId);
            attCmd.Parameters.AddWithValue("@orig", att.OriginalName);
            attCmd.Parameters.AddWithValue("@stored", att.StoredName);
            attCmd.Parameters.AddWithValue("@type", att.ContentType);
            attCmd.Parameters.AddWithValue("@size", att.SizeBytes);
            attCmd.Parameters.AddWithValue("@extracted", (object?)att.ExtractedText ?? DBNull.Value);
            await attCmd.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
        return itemId;
    }

    public async Task<bool> UpdateItemContentAsync(
        long id,
        string content,
        List<string> sourceUrls,
        string itemType,
        bool? isPinned = null)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        var now = DateTime.UtcNow.ToString("O");

        if (isPinned.HasValue)
        {
            cmd.CommandText = """
                UPDATE items
                SET content = @content,
                    source_urls = @sourceUrls,
                    item_type = @itemType,
                    is_pinned = @isPinned,
                    updated_at = @updatedAt,
                    embedding = NULL,
                    status = 'pending',
                    status_error = NULL
                WHERE id = @id;
                """;
            cmd.Parameters.AddWithValue("@isPinned", isPinned.Value);
        }
        else
        {
            cmd.CommandText = """
                UPDATE items
                SET content = @content,
                    source_urls = @sourceUrls,
                    item_type = @itemType,
                    updated_at = @updatedAt,
                    embedding = NULL,
                    status = 'pending',
                    status_error = NULL
                WHERE id = @id;
                """;
        }

        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@content", content);
        cmd.Parameters.AddWithValue("@sourceUrls", JsonSerializer.Serialize(sourceUrls));
        cmd.Parameters.AddWithValue("@itemType", itemType);
        cmd.Parameters.AddWithValue("@updatedAt", now);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<bool> SetItemPinnedAsync(long id, bool isPinned)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE items SET is_pinned = @pinned WHERE id = @id;";
        cmd.Parameters.AddWithValue("@pinned", isPinned);
        cmd.Parameters.AddWithValue("@id", id);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<bool> SetItemStatusAsync(long id, string status, string? error = null)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE items SET status = @status, status_error = @error WHERE id = @id;";
        cmd.Parameters.AddWithValue("@status", status);
        cmd.Parameters.AddWithValue("@error", (object?)error ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@id", id);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<InboxItemDto?> GetItemAsync(long id)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, content, item_type, ai_summary, source_urls, embedding IS NOT NULL,
                   created_at, updated_at, is_pinned, status, status_error
            FROM items
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", id);

        InboxItemDto? item = null;
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            if (await reader.ReadAsync())
            {
                item = ReadItemDto(reader);
            }
        }

        if (item is null) return null;

        var attMap = await GetAttachmentsForItemsAsync(conn, new[] { item.Id });
        if (attMap.TryGetValue(item.Id, out var list))
        {
            item.Attachments = list;
        }
        return item;
    }

    public async Task<List<InboxItemDto>> GetItemsAsync(string? filter = null, string? sort = "created_desc", int limit = 500)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();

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
                LIMIT @limit;
                """;
        }
        else
        {
            cmd.CommandText = $"""
                SELECT DISTINCT i.id, i.content, i.item_type, i.ai_summary, i.source_urls, i.embedding IS NOT NULL,
                       i.created_at, COALESCE(i.updated_at, i.created_at), i.is_pinned, i.status, i.status_error
                FROM items i
                LEFT JOIN attachments a ON a.item_id = i.id
                WHERE i.content ILIKE @q
                   OR COALESCE(i.ai_summary, '') ILIKE @q
                   OR COALESCE(a.original_name, '') ILIKE @q
                   OR COALESCE(a.extracted_text, '') ILIKE @q
                ORDER BY {orderBy}
                LIMIT @limit;
                """;
            cmd.Parameters.AddWithValue("@q", $"%{filter.Trim()}%");
        }
        cmd.Parameters.AddWithValue("@limit", Math.Clamp(limit, 1, 1000));

        var items = new List<InboxItemDto>();
        await using (var reader = await cmd.ExecuteReaderAsync())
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
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, content, item_type, ai_summary, source_urls, embedding,
                   created_at, COALESCE(updated_at, created_at), is_pinned, status, status_error
            FROM items
            ORDER BY is_pinned DESC, created_at DESC, id DESC;
            """;

        var records = new List<StoredItemRecord>();
        await using (var reader = await cmd.ExecuteReaderAsync())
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
                    IsPinned = reader.GetBoolean(8),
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
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM items WHERE status IN ('pending', 'failed') ORDER BY id ASC;";
        var ids = new List<long>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetInt64(0));
        }
        return ids;
    }

    public async Task UpdateItemEmbeddingAsync(long id, float[] embedding)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE items SET embedding = @emb WHERE id = @id;";
        cmd.Parameters.AddWithValue("@emb", FloatsToBytes(embedding));
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task UpdateItemSummaryAsync(long id, string summary)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE items SET ai_summary = @summary WHERE id = @id;";
        cmd.Parameters.AddWithValue("@summary", summary);
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task UpdateAttachmentExtractedTextAsync(long attachmentId, string text)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE attachments SET extracted_text = @text WHERE id = @id;";
        cmd.Parameters.AddWithValue("@text", text);
        cmd.Parameters.AddWithValue("@id", attachmentId);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<List<string>> DeleteItemAndReturnStoredFilesAsync(long id)
    {
        await using var conn = OpenConnection();
        var storedNames = new List<string>();
        await using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.CommandText = "SELECT stored_name FROM attachments WHERE item_id = @id;";
            selectCmd.Parameters.AddWithValue("@id", id);
            await using var reader = await selectCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                storedNames.Add(reader.GetString(0));
            }
        }

        await using (var delCmd = conn.CreateCommand())
        {
            delCmd.CommandText = "DELETE FROM items WHERE id = @id;";
            delCmd.Parameters.AddWithValue("@id", id);
            var deleted = await delCmd.ExecuteNonQueryAsync();
            return deleted > 0 ? storedNames : new List<string>();
        }
    }

    public async Task<AttachmentFileInfo?> GetAttachmentFileAsync(long attachmentId)
    {
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, original_name, stored_name, content_type
            FROM attachments
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", attachmentId);
        await using var reader = await cmd.ExecuteReaderAsync();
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
        cmd.CommandText = "SELECT value FROM settings WHERE key = @key;";
        cmd.Parameters.AddWithValue("@key", key);
        var result = cmd.ExecuteScalar();
        return result is null || result == DBNull.Value ? null : Convert.ToString(result);
    }

    public void SetSetting(string key, string value)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO settings (key, value) VALUES (@key, @value)
            ON CONFLICT(key) DO UPDATE SET value = EXCLUDED.value;
            """;
        cmd.Parameters.AddWithValue("@key", key);
        cmd.Parameters.AddWithValue("@value", value);
        cmd.ExecuteNonQuery();
    }

    public void DeleteSetting(string key)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM settings WHERE key = @key;";
        cmd.Parameters.AddWithValue("@key", key);
        cmd.ExecuteNonQuery();
    }

    public (int TotalItems, int EmbeddedItems, int PendingItems, int FailedItems, int TotalAttachments) GetStats()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM items)::int,
                (SELECT COUNT(*) FROM items WHERE embedding IS NOT NULL)::int,
                (SELECT COUNT(*) FROM items WHERE status = 'pending')::int,
                (SELECT COUNT(*) FROM items WHERE status = 'failed')::int,
                (SELECT COUNT(*) FROM attachments)::int;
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
        NpgsqlConnection conn, IEnumerable<long> itemIds)
    {
        var ids = itemIds.Distinct().ToArray();
        var map = new Dictionary<long, List<AttachmentDto>>();
        if (ids.Length == 0) return map;

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, item_id, original_name, content_type, size_bytes, extracted_text
            FROM attachments
            WHERE item_id = ANY(@ids)
            ORDER BY id ASC;
            """;
        cmd.Parameters.AddWithValue("@ids", ids);

        await using var reader = await cmd.ExecuteReaderAsync();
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

    private static InboxItemDto ReadItemDto(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Content = reader.GetString(1),
        ItemType = reader.GetString(2),
        AiSummary = reader.IsDBNull(3) ? null : reader.GetString(3),
        SourceUrls = DeserializeUrls(reader.GetString(4)),
        HasEmbedding = !reader.IsDBNull(5) && reader.GetBoolean(5),
        CreatedAt = reader.GetString(6),
        UpdatedAt = reader.GetString(7),
        IsPinned = reader.GetBoolean(8),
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
