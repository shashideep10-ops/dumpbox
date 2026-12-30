using System.Threading.Channels;

namespace SmartInbox.Services;

public class IndexingQueueService : BackgroundService
{
    private readonly Channel<long> _channel = Channel.CreateUnbounded<long>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });

    private readonly IDatabaseService _db;
    private readonly IFileStorageService _storage;
    private readonly GeminiService _gemini;
    private readonly ILogger<IndexingQueueService> _logger;

    public IndexingQueueService(
        IDatabaseService db,
        IFileStorageService storage,
        GeminiService gemini,
        ILogger<IndexingQueueService> logger)
    {
        _db = db;
        _storage = storage;
        _gemini = gemini;
        _logger = logger;
    }

    public void Enqueue(long itemId)
    {
        _channel.Writer.TryWrite(itemId);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var (apiKey, _) = _gemini.GetApiKeyInfo();
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                var pending = await _db.GetPendingOrFailedItemIdsAsync();
                foreach (var id in pending)
                {
                    Enqueue(id);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not scan pending items at startup.");
        }

        await foreach (var itemId in _channel.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await ProcessItemAsync(itemId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Background indexing failed for item {ItemId}", itemId);
                try
                {
                    await _db.SetItemStatusAsync(itemId, "failed", ex.Message);
                }
                catch { /* item may have been deleted */ }
            }
        }
    }

    private async Task ProcessItemAsync(long itemId, CancellationToken ct)
    {
        var item = await _db.GetItemAsync(itemId);
        if (item is null) return;

        var (apiKey, _) = _gemini.GetApiKeyInfo();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            await _db.SetItemStatusAsync(itemId, "pending", "No Gemini API key configured yet.");
            return;
        }

        await _db.SetItemStatusAsync(itemId, "pending", null);

        var errors = new List<string>();
        var summaryParts = new List<string>();

        foreach (var att in item.Attachments)
        {
            ct.ThrowIfCancellationRequested();

            var isImage = att.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
            var isPdf = att.ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) ||
                        att.OriginalName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(att.ExtractedText) && (isImage || isPdf))
            {
                var info = await _db.GetAttachmentFileAsync(att.Id);
                if (info is null) continue;

                var bytes = await _storage.ReadAllBytesAsync(info.StoredName);
                if (bytes is null || bytes.Length == 0) continue;

                var mime = isPdf ? "application/pdf" : att.ContentType;
                var (desc, descErr) = await _gemini.DescribeAttachmentWithStatusAsync(bytes, mime, att.OriginalName, item.Content);
                if (!string.IsNullOrWhiteSpace(desc))
                {
                    att.ExtractedText = desc;
                    await _db.UpdateAttachmentExtractedTextAsync(att.Id, desc);
                    summaryParts.Add(desc);
                }
                else if (!string.IsNullOrWhiteSpace(descErr))
                {
                    errors.Add(descErr);
                }
            }
            else if (!string.IsNullOrWhiteSpace(att.ExtractedText) && (isImage || isPdf))
            {
                summaryParts.Add(att.ExtractedText);
            }
        }

        if (await _db.GetItemAsync(itemId) is null) return;

        string? aiSummary = summaryParts.Count > 0 ? string.Join(" | ", summaryParts) : item.AiSummary;
        if (summaryParts.Count > 0)
        {
            await _db.UpdateItemSummaryAsync(itemId, aiSummary!);
        }

        var attTexts = item.Attachments.Select(a => $"{a.OriginalName} {a.ExtractedText}");
        var searchable = GeminiService.BuildSearchableText(item.Content, item.SourceUrls, aiSummary, attTexts);

        if (string.IsNullOrWhiteSpace(searchable))
        {
            await _db.SetItemStatusAsync(itemId, "indexed", null);
            return;
        }

        var (embedding, embErr) = await _gemini.GenerateEmbeddingWithStatusAsync(searchable);
        if (await _db.GetItemAsync(itemId) is null) return;

        if (embedding is not null)
        {
            await _db.UpdateItemEmbeddingAsync(itemId, embedding);
            await _db.SetItemStatusAsync(itemId, "indexed", errors.Count > 0 ? string.Join("; ", errors) : null);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(embErr)) errors.Add(embErr);
            await _db.SetItemStatusAsync(itemId, "failed", errors.Count > 0 ? string.Join("; ", errors) : "Embedding generation failed.");
        }
    }
}
