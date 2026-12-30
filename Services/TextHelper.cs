using System.Text.RegularExpressions;

namespace SmartInbox.Services;

public static partial class TextHelper
{
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml",
        ".log", ".html", ".htm", ".css", ".js", ".ts", ".py", ".cs", ".sql", ".ini", ".cfg", ".env"
    };

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "that", "this", "from", "are", "was", "were", "have", "has",
        "had", "not", "but", "what", "which", "who", "how", "why", "when", "where", "can", "could",
        "would", "should", "about", "into", "your", "you", "my", "our", "saved", "note", "notes",
        "find", "show", "give", "tell", "list", "did", "does", "any", "all", "some", "tool", "tools"
    };

    [GeneratedRegex(@"https?://[^\s<>""')]+", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"[a-zA-Z0-9]+", RegexOptions.Compiled)]
    private static partial Regex WordRegex();

    public static List<string> ExtractUrls(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();
        var urls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in UrlRegex().Matches(text))
        {
            var cleaned = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')');
            if (Uri.TryCreate(cleaned, UriKind.Absolute, out _))
            {
                urls.Add(cleaned);
            }
        }
        return urls.ToList();
    }

    public static bool IsPlainTextFile(string fileName, string contentType)
    {
        if (contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)) return true;
        if (contentType.Contains("json", StringComparison.OrdinalIgnoreCase) ||
            contentType.Contains("xml", StringComparison.OrdinalIgnoreCase) ||
            contentType.Contains("yaml", StringComparison.OrdinalIgnoreCase) ||
            contentType.Contains("csv", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && TextExtensions.Contains(ext);
    }

    public static string SanitizeFileName(string fileName)
    {
        var baseName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "file";
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(baseName.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return cleaned.Length > 100 ? cleaned[^100..] : cleaned;
    }

    public static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= maxLength ? value : value[..maxLength] + "...";
    }

    public static double CosineSimilarity(float[] a, float[] b)
    {
        if (a.Length == 0 || b.Length == 0 || a.Length != b.Length) return 0;
        double dot = 0, normA = 0, normB = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }
        var denom = Math.Sqrt(normA) * Math.Sqrt(normB);
        return denom == 0 ? 0 : dot / denom;
    }

    public static double KeywordScore(string query, string document)
    {
        if (string.IsNullOrWhiteSpace(query) || string.IsNullOrWhiteSpace(document)) return 0;

        var docLower = document.ToLowerInvariant();
        var queryLower = query.Trim().ToLowerInvariant();
        double score = 0;

        // Strong boost for exact phrase match
        if (docLower.Contains(queryLower))
        {
            score += 0.65;
        }

        var tokens = WordRegex().Matches(queryLower)
            .Select(m => m.Value)
            .Where(t => t.Length >= 2 && !StopWords.Contains(t))
            .Distinct()
            .ToList();

        if (tokens.Count == 0)
        {
            tokens = WordRegex().Matches(queryLower)
                .Select(m => m.Value)
                .Where(t => t.Length >= 2)
                .Distinct()
                .ToList();
        }

        if (tokens.Count == 0) return score;

        int matched = 0;
        foreach (var token in tokens)
        {
            if (docLower.Contains(token))
            {
                matched++;
                // Slight extra weight for whole-word match
                if (Regex.IsMatch(docLower, $@"\b{Regex.Escape(token)}\b"))
                {
                    score += 0.1;
                }
            }
        }

        score += (double)matched / tokens.Count;
        return Math.Min(score, 1.5);
    }
}
