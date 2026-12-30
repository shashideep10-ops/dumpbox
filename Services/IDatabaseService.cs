using SmartInbox.Models;

namespace SmartInbox.Services;

public interface IDatabaseService
{
    Task<long> CreateItemAsync(
        string content,
        string itemType,
        string? aiSummary,
        List<string> sourceUrls,
        float[]? embedding,
        string status,
        string? statusError,
        List<(string OriginalName, string StoredName, string ContentType, long SizeBytes, string? ExtractedText)> attachments);

    Task<bool> UpdateItemContentAsync(
        long id,
        string content,
        List<string> sourceUrls,
        string itemType,
        bool? isPinned = null);

    Task<bool> SetItemPinnedAsync(long id, bool isPinned);
    Task<bool> SetItemStatusAsync(long id, string status, string? error = null);
    Task<InboxItemDto?> GetItemAsync(long id);
    Task<List<InboxItemDto>> GetItemsAsync(string? filter = null, string? sort = "created_desc", int limit = 500);
    Task<List<StoredItemRecord>> GetAllForSearchAsync();
    Task<List<long>> GetPendingOrFailedItemIdsAsync();
    Task UpdateItemEmbeddingAsync(long id, float[] embedding);
    Task UpdateItemSummaryAsync(long id, string summary);
    Task UpdateAttachmentExtractedTextAsync(long attachmentId, string text);
    Task<List<string>> DeleteItemAndReturnStoredFilesAsync(long id);
    Task<AttachmentFileInfo?> GetAttachmentFileAsync(long attachmentId);
    string? GetSetting(string key);
    void SetSetting(string key, string value);
    void DeleteSetting(string key);
    (int TotalItems, int EmbeddedItems, int PendingItems, int FailedItems, int TotalAttachments) GetStats();
}
