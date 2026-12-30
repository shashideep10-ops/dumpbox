namespace SmartInbox.Models;

public class InboxItemDto
{
    public long Id { get; set; }
    public string Content { get; set; } = string.Empty;
    public string ItemType { get; set; } = "text";
    public string? AiSummary { get; set; }
    public List<string> SourceUrls { get; set; } = new();
    public List<AttachmentDto> Attachments { get; set; } = new();
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public bool IsPinned { get; set; }
    public string Status { get; set; } = "pending"; // "pending" | "indexed" | "failed"
    public string? StatusError { get; set; }
    public bool HasEmbedding { get; set; }
    public double? RelevanceScore { get; set; }
}

public class AttachmentDto
{
    public long Id { get; set; }
    public long ItemId { get; set; }
    public string OriginalName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public string? ExtractedText { get; set; }
    public string Url => $"/api/files/{Id}";
    public bool IsImage => ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
}

public class StoredItemRecord
{
    public InboxItemDto Item { get; set; } = new();
    public float[]? Embedding { get; set; }
}

public class UpdateItemRequest
{
    public string? Content { get; set; }
    public bool? IsPinned { get; set; }
}

public class SearchRequest
{
    public string Query { get; set; } = string.Empty;
}

public class SearchResponse
{
    public string Query { get; set; } = string.Empty;
    public string Answer { get; set; } = string.Empty;
    public string Mode { get; set; } = "gemini"; // "gemini" | "local"
    public string? Warning { get; set; }
    public List<InboxItemDto> Items { get; set; } = new();
}

public class SettingsResponse
{
    public bool HasKey { get; set; }
    public string MaskedKey { get; set; } = string.Empty;
    public string KeySource { get; set; } = "none"; // "database" | "env" | "config" | "none"
    public string ChatModel { get; set; } = "gemini-3.5-flash-lite";
    public string EmbeddingModel { get; set; } = "gemini-embedding-001";
    public int TotalItems { get; set; }
    public int EmbeddedItems { get; set; }
    public int PendingItems { get; set; }
    public int FailedItems { get; set; }
    public int TotalAttachments { get; set; }
}

public class UpdateSettingsRequest
{
    public string? ApiKey { get; set; }
    public bool ClearApiKey { get; set; }
    public string? ChatModel { get; set; }
    public string? EmbeddingModel { get; set; }
}

public class AttachmentFileInfo
{
    public long Id { get; set; }
    public string OriginalName { get; set; } = string.Empty;
    public string StoredName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
}
