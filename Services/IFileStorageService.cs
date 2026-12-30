namespace SmartInbox.Services;

public interface IFileStorageService
{
    Task SaveAsync(string storedName, Stream content, string contentType);
    Task<byte[]?> ReadAllBytesAsync(string storedName);
    Task<Stream?> OpenReadAsync(string storedName);
    Task DeleteAsync(string storedName);
}
