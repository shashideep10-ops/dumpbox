using System.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using SmartInbox.Models;
using SmartInbox.Services;

var builder = WebApplication.CreateBuilder(args);

// Respect cloud host PORT environment variable (Render, Railway, Fly.io)
var portEnv = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(portEnv) && int.TryParse(portEnv, out var port))
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
}

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 50 * 1024 * 1024; // 50 MB
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

// Choose Database Provider: Postgres (Supabase) when DATABASE_URL is set, else local SQLite
var databaseUrl = Environment.GetEnvironmentVariable("DATABASE_URL") ?? builder.Configuration["Database:Url"];
if (!string.IsNullOrWhiteSpace(databaseUrl))
{
    builder.Services.AddSingleton<IDatabaseService>(_ => new PostgresDatabaseService(databaseUrl));
}
else
{
    builder.Services.AddSingleton<IDatabaseService, DatabaseService>();
}

// Choose File Storage Provider: Supabase Storage when SUPABASE_URL + SUPABASE_SERVICE_KEY are set, else local disk
var supabaseUrl = Environment.GetEnvironmentVariable("SUPABASE_URL") ?? builder.Configuration["Supabase:Url"];
var supabaseKey = Environment.GetEnvironmentVariable("SUPABASE_SERVICE_KEY") ?? builder.Configuration["Supabase:ServiceKey"];
var supabaseBucket = Environment.GetEnvironmentVariable("SUPABASE_BUCKET") ?? builder.Configuration["Supabase:Bucket"] ?? "dumpbox";

if (!string.IsNullOrWhiteSpace(supabaseUrl) && !string.IsNullOrWhiteSpace(supabaseKey))
{
    builder.Services.AddSingleton<IFileStorageService>(sp =>
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        var logger = sp.GetRequiredService<ILogger<SupabaseStorageService>>();
        return new SupabaseStorageService(http, supabaseUrl, supabaseKey, supabaseBucket, logger);
    });
}
else
{
    builder.Services.AddSingleton<IFileStorageService, LocalFileStorageService>();
}

builder.Services.AddSingleton<AuthService>();
builder.Services.AddHttpClient<GeminiService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(45);
});
builder.Services.AddSingleton<IndexingQueueService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<IndexingQueueService>());

var app = builder.Build();

// Initialize DB & log active mode at startup
var dbInit = app.Services.GetRequiredService<IDatabaseService>();
var authInit = app.Services.GetRequiredService<AuthService>();
var storageInit = app.Services.GetRequiredService<IFileStorageService>();
app.Logger.LogInformation(
    "DumpBox mode => DB: {Db}, Storage: {Storage}, Auth: {Auth}",
    dbInit.GetType().Name,
    storageInit.GetType().Name,
    authInit.IsEnabled ? "Password protected" : "Disabled (local mode)");

app.UseForwardedHeaders();
app.UseDefaultFiles();
app.UseStaticFiles();

// Protect all /api/* routes except /api/auth/* when APP_PASSWORD is set
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? string.Empty;
    if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) &&
        !path.StartsWith("/api/auth/", StringComparison.OrdinalIgnoreCase))
    {
        var auth = context.RequestServices.GetRequiredService<AuthService>();
        if (!auth.IsAuthenticated(context))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "Authentication required." });
            return;
        }
    }
    await next();
});

// ─── Health & Auth ──────────────────────────────────────────────────────────

app.MapMethods("/health", new[] { "GET", "HEAD" }, (HttpContext ctx, string? db, IDatabaseService database) =>
{
    var checkDb = string.Equals(db, "1", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(db, "true", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(db, "yes", StringComparison.OrdinalIgnoreCase);

    var isHead = HttpMethods.IsHead(ctx.Request.Method);

    if (checkDb)
    {
        try
        {
            var stats = database.GetStats();
            return isHead
                ? Results.Ok()
                : Results.Ok(new { status = "ok", db = "ok", totalItems = stats.TotalItems });
        }
        catch (Exception ex)
        {
            return isHead
                ? Results.StatusCode(503)
                : Results.Json(new { status = "degraded", db = "error", error = ex.Message }, statusCode: 503);
        }
    }

    return isHead ? Results.Ok() : Results.Ok(new { status = "ok" });
});

app.MapGet("/api/auth/status", (HttpContext ctx, AuthService auth) =>
{
    return Results.Ok(new
    {
        authEnabled = auth.IsEnabled,
        authenticated = auth.IsAuthenticated(ctx)
    });
});

app.MapPost("/api/auth/login", (LoginRequest req, HttpContext ctx, AuthService auth) =>
{
    if (!auth.IsEnabled)
    {
        return Results.Ok(new { ok = true, authEnabled = false, authenticated = true });
    }

    if (!auth.VerifyPassword(req.Password))
    {
        return Results.Json(new { ok = false, error = "Incorrect password or PIN." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    var lifetime = TimeSpan.FromDays(30);
    var token = auth.CreateSessionToken(lifetime);
    ctx.Response.Cookies.Append(AuthService.CookieName, token, auth.BuildCookieOptions(ctx, lifetime));
    return Results.Ok(new { ok = true, authEnabled = true, authenticated = true });
});

app.MapPost("/api/auth/logout", (HttpContext ctx, AuthService auth) =>
{
    ctx.Response.Cookies.Delete(AuthService.CookieName, new CookieOptions { Path = "/" });
    return Results.Ok(new { ok = true });
});

// ─── Items ──────────────────────────────────────────────────────────────────

app.MapGet("/api/items", async (string? q, string? sort, int? limit, IDatabaseService db) =>
{
    var items = await db.GetItemsAsync(q, sort ?? "created_desc", limit ?? 500);
    return Results.Ok(items);
});

app.MapGet("/api/items/{id:long}", async (long id, IDatabaseService db) =>
{
    var item = await db.GetItemAsync(id);
    return item is null ? Results.NotFound() : Results.Ok(item);
});

app.MapPost("/api/items", async (
    HttpRequest req,
    IDatabaseService db,
    IFileStorageService storage,
    GeminiService gemini,
    IndexingQueueService queue) =>
{
    if (!req.HasFormContentType)
    {
        return Results.BadRequest(new { error = "Expected multipart/form-data request." });
    }

    var form = await req.ReadFormAsync();
    var content = form["content"].ToString().Trim();
    var files = form.Files;

    if (string.IsNullOrWhiteSpace(content) && files.Count == 0)
    {
        return Results.BadRequest(new { error = "Please enter some text or attach a file/image." });
    }

    var sourceUrls = TextHelper.ExtractUrls(content);
    var savedAttachments = new List<(string OriginalName, string StoredName, string ContentType, long SizeBytes, string? ExtractedText)>();

    // Save raw files to storage provider FIRST before calling Gemini APIs
    foreach (var file in files)
    {
        if (file.Length == 0) continue;

        var origName = TextHelper.SanitizeFileName(file.FileName);
        var storedName = $"{Guid.NewGuid():N}_{origName}";
        var contentType = string.IsNullOrWhiteSpace(file.ContentType)
            ? "application/octet-stream"
            : file.ContentType;

        string? extractedText = null;
        await using var stream = file.OpenReadStream();
        if (TextHelper.IsPlainTextFile(origName, contentType))
        {
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            var bytes = ms.ToArray();
            try { extractedText = TextHelper.Truncate(Encoding.UTF8.GetString(bytes), 12000); } catch { }
            ms.Position = 0;
            await storage.SaveAsync(storedName, ms, contentType);
        }
        else
        {
            await storage.SaveAsync(storedName, stream, contentType);
        }

        savedAttachments.Add((origName, storedName, contentType, file.Length, extractedText));
    }

    string itemType;
    if (savedAttachments.Any(a => a.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)))
        itemType = "image";
    else if (savedAttachments.Count > 0)
        itemType = "file";
    else if (sourceUrls.Count > 0)
        itemType = "link";
    else
        itemType = "text";

    var (apiKey, _) = gemini.GetApiKeyInfo();
    var hasGemini = !string.IsNullOrWhiteSpace(apiKey);
    var initialError = hasGemini ? null : "No Gemini API key configured yet.";

    var id = await db.CreateItemAsync(
        content,
        itemType,
        aiSummary: null,
        sourceUrls,
        embedding: null,
        status: "pending",
        statusError: initialError,
        attachments: savedAttachments);

    if (hasGemini)
    {
        queue.Enqueue(id);
    }

    var created = await db.GetItemAsync(id);
    return Results.Created($"/api/items/{id}", created);
});

async Task<IResult> HandleUpdateItemAsync(long id, UpdateItemRequest req, IDatabaseService db, GeminiService gemini, IndexingQueueService queue)
{
    var existing = await db.GetItemAsync(id);
    if (existing is null) return Results.NotFound();

    if (req.Content is null && req.IsPinned.HasValue)
    {
        await db.SetItemPinnedAsync(id, req.IsPinned.Value);
        var updatedPin = await db.GetItemAsync(id);
        return Results.Ok(updatedPin);
    }

    var newContent = (req.Content ?? existing.Content).Trim();
    if (string.IsNullOrWhiteSpace(newContent) && existing.Attachments.Count == 0)
    {
        return Results.BadRequest(new { error = "Note content cannot be empty when there are no attachments." });
    }

    var sourceUrls = TextHelper.ExtractUrls(newContent);
    string itemType;
    if (existing.Attachments.Any(a => a.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)))
        itemType = "image";
    else if (existing.Attachments.Count > 0)
        itemType = "file";
    else if (sourceUrls.Count > 0)
        itemType = "link";
    else
        itemType = "text";

    await db.UpdateItemContentAsync(id, newContent, sourceUrls, itemType, req.IsPinned);

    var (apiKey, _) = gemini.GetApiKeyInfo();
    if (!string.IsNullOrWhiteSpace(apiKey))
    {
        queue.Enqueue(id);
    }
    else
    {
        await db.SetItemStatusAsync(id, "pending", "No Gemini API key configured yet.");
    }

    var updated = await db.GetItemAsync(id);
    return Results.Ok(updated);
}

app.MapPut("/api/items/{id:long}", HandleUpdateItemAsync);
app.MapPatch("/api/items/{id:long}", HandleUpdateItemAsync);

app.MapPost("/api/items/{id:long}/retry", async (long id, IDatabaseService db, GeminiService gemini, IndexingQueueService queue) =>
{
    var item = await db.GetItemAsync(id);
    if (item is null) return Results.NotFound();

    var (apiKey, _) = gemini.GetApiKeyInfo();
    if (string.IsNullOrWhiteSpace(apiKey))
    {
        return Results.BadRequest(new { error = "Add a Gemini API key in Settings first." });
    }

    await db.SetItemStatusAsync(id, "pending", null);
    queue.Enqueue(id);

    var updated = await db.GetItemAsync(id);
    return Results.Ok(updated);
});

app.MapDelete("/api/items/{id:long}", async (long id, IDatabaseService db, IFileStorageService storage) =>
{
    var existing = await db.GetItemAsync(id);
    if (existing is null) return Results.NotFound();

    var storedFiles = await db.DeleteItemAndReturnStoredFilesAsync(id);
    foreach (var storedName in storedFiles)
    {
        await storage.DeleteAsync(storedName);
    }
    return Results.NoContent();
});

app.MapGet("/api/files/{attachmentId:long}", async (long attachmentId, IDatabaseService db, IFileStorageService storage) =>
{
    var info = await db.GetAttachmentFileAsync(attachmentId);
    if (info is null) return Results.NotFound();

    var stream = await storage.OpenReadAsync(info.StoredName);
    if (stream is null) return Results.NotFound();

    var isInline = info.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
                   info.ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) ||
                   info.ContentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase);

    return isInline
        ? Results.Stream(stream, info.ContentType)
        : Results.Stream(stream, info.ContentType, info.OriginalName);
});

// ─── Smart Search (Gemini + Hybrid Retrieval) ───────────────────────────────

app.MapPost("/api/search", async (SearchRequest request, IDatabaseService db, GeminiService gemini) =>
{
    var query = request.Query?.Trim() ?? string.Empty;
    if (string.IsNullOrWhiteSpace(query))
    {
        return Results.BadRequest(new { error = "Please enter a question or search query." });
    }

    var allRecords = await db.GetAllForSearchAsync();
    if (allRecords.Count == 0)
    {
        return Results.Ok(new SearchResponse
        {
            Query = query,
            Answer = "Your inbox is empty right now. Dump a few notes, links, files, or images above, then ask me anything!",
            Mode = "local",
            Items = new List<InboxItemDto>()
        });
    }

    var (apiKey, _) = gemini.GetApiKeyInfo();
    var hasGemini = !string.IsNullOrWhiteSpace(apiKey);

    float[]? queryEmbedding = null;
    if (hasGemini)
    {
        queryEmbedding = await gemini.GenerateEmbeddingAsync(query);
    }

    var scored = allRecords.Select(r =>
    {
        var attTexts = r.Item.Attachments.Select(a => $"{a.OriginalName} {a.ExtractedText}");
        var docText = GeminiService.BuildSearchableText(r.Item.Content, r.Item.SourceUrls, r.Item.AiSummary, attTexts);
        var kwScore = TextHelper.KeywordScore(query, docText);
        var semScore = (queryEmbedding is not null && r.Embedding is not null)
            ? Math.Max(0, TextHelper.CosineSimilarity(queryEmbedding, r.Embedding))
            : 0;

        double combined = (queryEmbedding is not null && r.Embedding is not null)
            ? (semScore * 0.65) + (Math.Min(kwScore, 1.0) * 0.35)
            : kwScore;

        r.Item.RelevanceScore = Math.Round(combined, 3);
        return (Record: r, Combined: combined, KwScore: kwScore, SemScore: semScore);
    })
    .OrderByDescending(x => x.Combined)
    .ThenByDescending(x => x.Record.Item.CreatedAt)
    .ToList();

    var candidateLimit = Math.Min(scored.Count, 40);
    var candidates = scored.Take(candidateLimit).Select(x => x.Record.Item).ToList();

    if (hasGemini)
    {
        var (answer, matchedIds, error) = await gemini.AnswerQuestionAsync(query, candidates);
        if (error is null)
        {
            var lookup = candidates.ToDictionary(c => c.Id);
            var matchedItems = matchedIds
                .Where(id => lookup.ContainsKey(id))
                .Select(id => lookup[id])
                .ToList();

            return Results.Ok(new SearchResponse
            {
                Query = query,
                Answer = answer,
                Mode = "gemini",
                Items = matchedItems
            });
        }

        var fallbackItems = scored
            .Where(x => x.KwScore > 0 || x.SemScore > 0.35)
            .Take(15)
            .Select(x => x.Record.Item)
            .ToList();

        return Results.Ok(new SearchResponse
        {
            Query = query,
            Answer = fallbackItems.Count > 0
                ? $"Showing {fallbackItems.Count} local match{(fallbackItems.Count == 1 ? "" : "es")} while Gemini is unavailable."
                : "No local keyword matches found while Gemini is unavailable.",
            Mode = "local",
            Warning = error,
            Items = fallbackItems
        });
    }

    var localMatches = scored
        .Where(x => x.KwScore > 0)
        .Take(20)
        .Select(x => x.Record.Item)
        .ToList();

    return Results.Ok(new SearchResponse
    {
        Query = query,
        Answer = localMatches.Count > 0
            ? $"Found {localMatches.Count} keyword match{(localMatches.Count == 1 ? "" : "es")}. Add your Google Gemini API key in **Settings** to unlock semantic search and direct AI answers."
            : "No exact keyword matches found. Add your Google Gemini API key in **Settings** so Gemini can understand natural-language questions and images.",
        Mode = "local",
        Warning = "Gemini API key not configured yet.",
        Items = localMatches
    });
});

// ─── Settings & Re-indexing ─────────────────────────────────────────────────

app.MapGet("/api/settings", (IDatabaseService db, GeminiService gemini) =>
{
    var (key, source) = gemini.GetApiKeyInfo();
    var stats = db.GetStats();
    return Results.Ok(new SettingsResponse
    {
        HasKey = !string.IsNullOrWhiteSpace(key),
        MaskedKey = GeminiService.MaskKey(key),
        KeySource = source,
        ChatModel = gemini.GetChatModel(),
        EmbeddingModel = gemini.GetEmbeddingModel(),
        TotalItems = stats.TotalItems,
        EmbeddedItems = stats.EmbeddedItems,
        PendingItems = stats.PendingItems,
        FailedItems = stats.FailedItems,
        TotalAttachments = stats.TotalAttachments
    });
});

app.MapPut("/api/settings", (UpdateSettingsRequest req, IDatabaseService db, GeminiService gemini) =>
{
    if (req.ClearApiKey)
    {
        db.DeleteSetting("gemini_api_key");
    }
    else if (!string.IsNullOrWhiteSpace(req.ApiKey))
    {
        db.SetSetting("gemini_api_key", req.ApiKey.Trim());
    }

    if (!string.IsNullOrWhiteSpace(req.ChatModel))
    {
        db.SetSetting("chat_model", req.ChatModel.Trim());
    }

    if (!string.IsNullOrWhiteSpace(req.EmbeddingModel))
    {
        db.SetSetting("embedding_model", req.EmbeddingModel.Trim());
    }

    var (key, source) = gemini.GetApiKeyInfo();
    var stats = db.GetStats();
    return Results.Ok(new SettingsResponse
    {
        HasKey = !string.IsNullOrWhiteSpace(key),
        MaskedKey = GeminiService.MaskKey(key),
        KeySource = source,
        ChatModel = gemini.GetChatModel(),
        EmbeddingModel = gemini.GetEmbeddingModel(),
        TotalItems = stats.TotalItems,
        EmbeddedItems = stats.EmbeddedItems,
        PendingItems = stats.PendingItems,
        FailedItems = stats.FailedItems,
        TotalAttachments = stats.TotalAttachments
    });
});

app.MapPost("/api/settings/test", async (GeminiService gemini) =>
{
    var (ok, message) = await gemini.TestConnectionAsync();
    return Results.Ok(new { ok, message });
});

app.MapPost("/api/items/reindex", async (IDatabaseService db, GeminiService gemini, IndexingQueueService queue) =>
{
    var (apiKey, _) = gemini.GetApiKeyInfo();
    if (string.IsNullOrWhiteSpace(apiKey))
    {
        return Results.BadRequest(new { error = "Add a Gemini API key in Settings first." });
    }

    var records = await db.GetAllForSearchAsync();
    int queuedCount = 0;

    foreach (var rec in records)
    {
        var needsWork = rec.Embedding is null ||
                        rec.Embedding.Length == 0 ||
                        rec.Item.Status != "indexed" ||
                        rec.Item.Attachments.Any(a =>
                            string.IsNullOrWhiteSpace(a.ExtractedText) &&
                            (a.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
                             a.ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase)));

        if (needsWork)
        {
            await db.SetItemStatusAsync(rec.Item.Id, "pending", null);
            queue.Enqueue(rec.Item.Id);
            queuedCount++;
        }
    }

    return Results.Ok(new
    {
        queuedCount,
        totalItems = records.Count
    });
});

app.Run();

public record LoginRequest(string? Password);
