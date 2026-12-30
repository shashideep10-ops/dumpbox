using System.Net.Http.Headers;

namespace SmartInbox.Services;

public class SupabaseStorageService : IFileStorageService
{
    private readonly HttpClient _http;
    private readonly string _supabaseUrl;
    private readonly string _serviceKey;
    private readonly string _bucket;
    private readonly ILogger<SupabaseStorageService> _logger;

    public SupabaseStorageService(
        HttpClient http,
        string supabaseUrl,
        string serviceKey,
        string bucket,
        ILogger<SupabaseStorageService> logger)
    {
        _http = http;
        _supabaseUrl = supabaseUrl.TrimEnd('/');
        _serviceKey = serviceKey.Trim();
        _bucket = string.IsNullOrWhiteSpace(bucket) ? "dumpbox" : bucket.Trim();
        _logger = logger;
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string storedName)
    {
        var encodedName = Uri.EscapeDataString(Path.GetFileName(storedName));
        var url = $"{_supabaseUrl}/storage/v1/object/{_bucket}/{encodedName}";
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _serviceKey);
        req.Headers.Add("apikey", _serviceKey);
        return req;
    }

    public async Task SaveAsync(string storedName, Stream content, string contentType)
    {
        using var req = CreateRequest(HttpMethod.Post, storedName);
        req.Headers.Add("x-upsert", "true");
        using var ms = new MemoryStream();
        await content.CopyToAsync(ms);
        req.Content = new ByteArrayContent(ms.ToArray());
        req.Content.Headers.ContentType = new MediaTypeHeaderValue(
            string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);

        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode)
        {
            var err = await res.Content.ReadAsStringAsync();
            _logger.LogError("Supabase upload failed ({Status}): {Error}", (int)res.StatusCode, err);
            throw new InvalidOperationException($"Supabase Storage upload failed ({(int)res.StatusCode}): {err}");
        }
    }

    public async Task<byte[]?> ReadAllBytesAsync(string storedName)
    {
        using var req = CreateRequest(HttpMethod.Get, storedName);
        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode) return null;
        return await res.Content.ReadAsByteArrayAsync();
    }

    public async Task<Stream?> OpenReadAsync(string storedName)
    {
        var bytes = await ReadAllBytesAsync(storedName);
        return bytes is null ? null : new MemoryStream(bytes);
    }

    public async Task DeleteAsync(string storedName)
    {
        using var req = CreateRequest(HttpMethod.Delete, storedName);
        try
        {
            using var res = await _http.SendAsync(req);
            if (!res.IsSuccessStatusCode)
            {
                var err = await res.Content.ReadAsStringAsync();
                _logger.LogWarning("Supabase delete returned ({Status}): {Error}", (int)res.StatusCode, err);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Supabase delete failed for {StoredName}", storedName);
        }
    }
}
