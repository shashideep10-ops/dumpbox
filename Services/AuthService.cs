using System.Security.Cryptography;
using System.Text;

namespace SmartInbox.Services;

public class AuthService
{
    public const string CookieName = "dumpbox_session";
    private readonly string? _password;
    private readonly byte[] _signingKey;

    public bool IsEnabled => !string.IsNullOrEmpty(_password);

    public AuthService(IConfiguration config)
    {
        var envPass = Environment.GetEnvironmentVariable("APP_PASSWORD");
        var cfgPass = config["App:Password"];
        var raw = !string.IsNullOrEmpty(envPass) ? envPass : cfgPass;
        _password = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

        // Derive a stable signing key from the password (or optional AUTH_SECRET)
        var secret = Environment.GetEnvironmentVariable("AUTH_SECRET") ?? _password ?? Guid.NewGuid().ToString("N");
        _signingKey = SHA256.HashData(Encoding.UTF8.GetBytes($"dumpbox-v1::{secret}"));
    }

    public bool VerifyPassword(string? candidate)
    {
        if (!IsEnabled) return true;
        if (string.IsNullOrEmpty(candidate)) return false;

        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(_password!));
        var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
    }

    public string CreateSessionToken(TimeSpan lifetime)
    {
        var expiresAt = DateTimeOffset.UtcNow.Add(lifetime).ToUnixTimeSeconds();
        var payload = expiresAt.ToString();
        var sig = ComputeSignature(payload);
        return $"{payload}.{sig}";
    }

    public bool IsAuthenticated(HttpContext context)
    {
        if (!IsEnabled) return true;
        if (!context.Request.Cookies.TryGetValue(CookieName, out var token) || string.IsNullOrWhiteSpace(token))
            return false;

        var parts = token.Split('.', 2);
        if (parts.Length != 2) return false;

        if (!long.TryParse(parts[0], out var expiresAt)) return false;
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > expiresAt) return false;

        var expectedSig = ComputeSignature(parts[0]);
        var expectedBytes = Encoding.UTF8.GetBytes(expectedSig);
        var actualBytes = Encoding.UTF8.GetBytes(parts[1]);
        return expectedBytes.Length == actualBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    public CookieOptions BuildCookieOptions(HttpContext context, TimeSpan lifetime) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = context.Request.IsHttps,
        Path = "/",
        MaxAge = lifetime,
        IsEssential = true
    };

    private string ComputeSignature(string payload)
    {
        var bytes = Encoding.UTF8.GetBytes(payload);
        using var hmac = new HMACSHA256(_signingKey);
        return Convert.ToHexString(hmac.ComputeHash(bytes)).ToLowerInvariant();
    }
}
