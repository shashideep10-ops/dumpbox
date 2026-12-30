namespace SmartInbox.Services;

public class LocalFileStorageService : IFileStorageService
{
    public string UploadsPath { get; }

    public LocalFileStorageService(IWebHostEnvironment env)
    {
        UploadsPath = Path.Combine(env.ContentRootPath, "data", "uploads");
        Directory.CreateDirectory(UploadsPath);
    }

    public async Task SaveAsync(string storedName, Stream content, string contentType)
    {
        var fullPath = Path.Combine(UploadsPath, Path.GetFileName(storedName));
        await using var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
        await content.CopyToAsync(fs);
    }

    public async Task<byte[]?> ReadAllBytesAsync(string storedName)
    {
        var fullPath = Path.Combine(UploadsPath, Path.GetFileName(storedName));
        if (!File.Exists(fullPath)) return null;
        return await File.ReadAllBytesAsync(fullPath);
    }

    public Task<Stream?> OpenReadAsync(string storedName)
    {
        var fullPath = Path.Combine(UploadsPath, Path.GetFileName(storedName));
        if (!File.Exists(fullPath)) return Task.FromResult<Stream?>(null);
        Stream stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Task.FromResult<Stream?>(stream);
    }

    public Task DeleteAsync(string storedName)
    {
        var fullPath = Path.Combine(UploadsPath, Path.GetFileName(storedName));
        if (File.Exists(fullPath))
        {
            try { File.Delete(fullPath); } catch { /* ignore */ }
        }
        return Task.CompletedTask;
    }
}
