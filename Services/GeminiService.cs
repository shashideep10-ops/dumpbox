using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using SmartInbox.Models;

namespace SmartInbox.Services;

public class GeminiService
{
    private const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta/models";
    public const string DefaultChatModel = "gemini-3.5-flash-lite";
    public const string DefaultEmbeddingModel = "gemini-embedding-001";

    private readonly HttpClient _http;
    private readonly IDatabaseService _db;
    private readonly IConfiguration _config;
    private readonly ILogger<GeminiService> _logger;

    public GeminiService(
        HttpClient http,
        IDatabaseService db,
        IConfiguration config,
        ILogger<GeminiService> logger)
    {
        _http = http;
        _db = db;
        _config = config;
        _logger = logger;
    }

    public (string? Key, string Source) GetApiKeyInfo()
    {
        var dbKey = _db.GetSetting("gemini_api_key");
        if (!string.IsNullOrWhiteSpace(dbKey)) return (dbKey.Trim(), "database");

        var envKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        if (!string.IsNullOrWhiteSpace(envKey)) return (envKey.Trim(), "env");

        var cfgKey = _config["Gemini:ApiKey"];
        if (!string.IsNullOrWhiteSpace(cfgKey)) return (cfgKey.Trim(), "config");

        return (null, "none");
    }

    public string GetChatModel()
    {
        var m = _db.GetSetting("chat_model");
        return string.IsNullOrWhiteSpace(m) ? DefaultChatModel : m.Trim();
    }

    public string GetEmbeddingModel()
    {
        var m = _db.GetSetting("embedding_model");
        return string.IsNullOrWhiteSpace(m) ? DefaultEmbeddingModel : m.Trim();
    }

    public static string MaskKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;
        if (key.Length <= 8) return new string('*', key.Length);
        return $"{key[..4]}...{key[^4..]}";
    }

    public async Task<(bool Ok, string Message)> TestConnectionAsync()
    {
        var (apiKey, _) = GetApiKeyInfo();
        if (string.IsNullOrWhiteSpace(apiKey))
            return (false, "No Gemini API key configured.");

        var model = GetChatModel();
        var url = $"{BaseUrl}/{model}:generateContent?key={Uri.EscapeDataString(apiKey)}";
        var payload = new
        {
            contents = new[]
            {
                new
                {
                    parts = new[] { new { text = "Reply with only: OK" } }
                }
            },
            generationConfig = new { maxOutputTokens = 16 }
        };

        try
        {
            using var res = await _http.PostAsJsonAsync(url, payload);
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
            {
                return (false, ParseApiError(body, (int)res.StatusCode));
            }
            return (true, $"Connected to {model} successfully!");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<float[]?> GenerateEmbeddingAsync(string text)
    {
        var (vec, _) = await GenerateEmbeddingWithStatusAsync(text);
        return vec;
    }

    public async Task<(float[]? Vector, string? Error)> GenerateEmbeddingWithStatusAsync(string text)
    {
        var (apiKey, _) = GetApiKeyInfo();
        if (string.IsNullOrWhiteSpace(apiKey))
            return (null, "No Gemini API key configured.");
        if (string.IsNullOrWhiteSpace(text))
            return (null, null);

        var model = GetEmbeddingModel();
        var url = $"{BaseUrl}/{model}:embedContent?key={Uri.EscapeDataString(apiKey)}";
        var clipped = TextHelper.Truncate(text, 8000);

        var payload = new
        {
            model = $"models/{model}",
            content = new
            {
                parts = new[] { new { text = clipped } }
            }
        };

        try
        {
            using var res = await _http.PostAsJsonAsync(url, payload);
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
            {
                var err = ParseApiError(body, (int)res.StatusCode);
                _logger.LogWarning("Embedding failed: {Error}", err);
                return (null, err);
            }

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("embedding", out var emb) &&
                emb.TryGetProperty("values", out var values))
            {
                var list = new List<float>();
                foreach (var v in values.EnumerateArray())
                {
                    list.Add(v.GetSingle());
                }
                return list.Count > 0 ? (list.ToArray(), null) : (null, "Empty embedding vector returned.");
            }
            return (null, "Unexpected embedding response format.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Embedding exception");
            return (null, ex.Message);
        }
    }

    public async Task<string?> DescribeAttachmentAsync(byte[] bytes, string mimeType, string fileName, string? userNote)
    {
        var (desc, _) = await DescribeAttachmentWithStatusAsync(bytes, mimeType, fileName, userNote);
        return desc;
    }

    public async Task<(string? Description, string? Error)> DescribeAttachmentWithStatusAsync(byte[] bytes, string mimeType, string fileName, string? userNote)
    {
        var (apiKey, _) = GetApiKeyInfo();
        if (string.IsNullOrWhiteSpace(apiKey)) return (null, "No Gemini API key configured.");

        // Limit inline multimodal payload to 15 MB
        if (bytes.Length == 0 || bytes.Length > 15 * 1024 * 1024) return (null, "File too large for inline Gemini Vision (max 15 MB).");

        var model = GetChatModel();
        var url = $"{BaseUrl}/{model}:generateContent?key={Uri.EscapeDataString(apiKey)}";
        var prompt = $"""
            The user saved this file/image ("{fileName}") into their personal "dump everything" inbox.
            User note: {(string.IsNullOrWhiteSpace(userNote) ? "(none)" : userNote)}
            Provide a concise, searchable description (max 4 sentences) capturing:
            - What it is (e.g., website screenshot, chart, tool, diagram, document)
            - Key visible text, names, tools, URLs, or concepts
            Keep it plain text and factual so future searches can find it easily.
            """;

        var payload = new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new { text = prompt },
                        new
                        {
                            inline_data = new
                            {
                                mime_type = mimeType,
                                data = Convert.ToBase64String(bytes)
                            }
                        }
                    }
                }
            },
            generationConfig = new { maxOutputTokens = 300, temperature = 0.2 }
        };

        try
        {
            using var res = await _http.PostAsJsonAsync(url, payload);
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
            {
                var err = ParseApiError(body, (int)res.StatusCode);
                _logger.LogWarning("DescribeAttachment failed: {Error}", err);
                return (null, err);
            }
            return (ExtractResponseText(body)?.Trim(), null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DescribeAttachment exception");
            return (null, ex.Message);
        }
    }

    public async Task<(string Answer, List<long> MatchedIds, string? Error)> AnswerQuestionAsync(
        string question,
        List<InboxItemDto> candidates)
    {
        var (apiKey, _) = GetApiKeyInfo();
        if (string.IsNullOrWhiteSpace(apiKey))
            return (string.Empty, new List<long>(), "NO_KEY");

        var model = GetChatModel();
        var url = $"{BaseUrl}/{model}:generateContent?key={Uri.EscapeDataString(apiKey)}";

        var contextBuilder = new StringBuilder();
        foreach (var item in candidates)
        {
            contextBuilder.AppendLine($"--- ITEM #{item.Id} ({item.CreatedAt[..Math.Min(10, item.CreatedAt.Length)]}) [{item.ItemType}] ---");
            if (!string.IsNullOrWhiteSpace(item.Content))
                contextBuilder.AppendLine($"Content: {TextHelper.Truncate(item.Content, 1500)}");
            if (item.SourceUrls.Count > 0)
                contextBuilder.AppendLine($"URLs: {string.Join(", ", item.SourceUrls)}");
            if (!string.IsNullOrWhiteSpace(item.AiSummary))
                contextBuilder.AppendLine($"AI Summary: {TextHelper.Truncate(item.AiSummary, 600)}");
            foreach (var att in item.Attachments)
            {
                contextBuilder.AppendLine($"Attachment: {att.OriginalName} ({att.ContentType})");
                if (!string.IsNullOrWhiteSpace(att.ExtractedText))
                    contextBuilder.AppendLine($"  Extracted: {TextHelper.Truncate(att.ExtractedText, 800)}");
            }
            contextBuilder.AppendLine();
        }

        var prompt = $$"""
            You are the AI brain of the user's personal "dump everything" inbox.
            The user is asking a natural-language question to find relevant notes, websites, tools, ideas, images, or files they saved earlier.

            User Question: "{{question}}"

            Saved Inbox Items:
            {{contextBuilder}}

            Instructions:
            - Answer directly, clearly, and concisely using ONLY the saved inbox items above.
            - If one or more items match, highlight the best ones (mention their names/links/key takeaways so the user gets the answer immediately without scrolling).
            - Include URLs inline when relevant.
            - If nothing in the saved items matches the question, clearly say you didn't find anything matching in their saved inbox.
            - Return ONLY valid JSON with this exact shape:
              {
                "answer": "Your concise helpful answer in clean markdown.",
                "matchedIds": [12, 5]
              }
            - matchedIds must contain ONLY IDs from the items above that are genuinely relevant, ordered from most to least relevant. Use [] if none match.
            """;

        var payload = new
        {
            contents = new[]
            {
                new { parts = new[] { new { text = prompt } } }
            },
            generationConfig = new
            {
                temperature = 0.2,
                responseMimeType = "application/json"
            }
        };

        try
        {
            using var res = await _http.PostAsJsonAsync(url, payload);
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode)
            {
                return (string.Empty, new List<long>(), ParseApiError(body, (int)res.StatusCode));
            }

            var rawText = ExtractResponseText(body);
            if (string.IsNullOrWhiteSpace(rawText))
            {
                return (string.Empty, new List<long>(), "Gemini returned an empty response.");
            }

            var cleaned = StripMarkdownFences(rawText);
            using var parsed = JsonDocument.Parse(cleaned);
            var answer = parsed.RootElement.TryGetProperty("answer", out var a)
                ? a.GetString() ?? string.Empty
                : rawText;

            var matchedIds = new List<long>();
            if (parsed.RootElement.TryGetProperty("matchedIds", out var ids) &&
                ids.ValueKind == JsonValueKind.Array)
            {
                var validIds = candidates.Select(c => c.Id).ToHashSet();
                foreach (var el in ids.EnumerateArray())
                {
                    if (el.TryGetInt64(out var id) && validIds.Contains(id) && !matchedIds.Contains(id))
                    {
                        matchedIds.Add(id);
                    }
                }
            }

            return (answer, matchedIds, null);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to parse Gemini JSON answer");
            return (string.Empty, new List<long>(), "Could not parse Gemini response.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gemini answer failed");
            return (string.Empty, new List<long>(), ex.Message);
        }
    }

    public static string BuildSearchableText(string content, List<string> urls, string? aiSummary, IEnumerable<string> attachmentTexts)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(content)) sb.AppendLine(content);
        if (urls.Count > 0) sb.AppendLine(string.Join(" ", urls));
        if (!string.IsNullOrWhiteSpace(aiSummary)) sb.AppendLine(aiSummary);
        foreach (var t in attachmentTexts)
        {
            if (!string.IsNullOrWhiteSpace(t)) sb.AppendLine(t);
        }
        return sb.ToString().Trim();
    }

    private static string? ExtractResponseText(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("candidates", out var candidates) &&
                candidates.GetArrayLength() > 0)
            {
                var first = candidates[0];
                if (first.TryGetProperty("content", out var content) &&
                    content.TryGetProperty("parts", out var parts) &&
                    parts.GetArrayLength() > 0)
                {
                    return parts[0].TryGetProperty("text", out var text) ? text.GetString() : null;
                }
            }
        }
        catch { /* ignore */ }
        return null;
    }

    private static string StripMarkdownFences(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.StartsWith("```"))
        {
            var firstNewline = trimmed.IndexOf('\n');
            if (firstNewline >= 0) trimmed = trimmed[(firstNewline + 1)..];
            if (trimmed.EndsWith("```")) trimmed = trimmed[..^3];
        }
        return trimmed.Trim();
    }

    private static string ParseApiError(string body, int statusCode)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var msg))
            {
                return $"Gemini API error ({statusCode}): {msg.GetString()}";
            }
        }
        catch { /* ignore */ }
        return $"Gemini API error ({statusCode}).";
    }
}
