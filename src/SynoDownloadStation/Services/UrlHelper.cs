using System.Globalization;
using System.Text;

namespace SynoDownloadStation.Services;

public static class UrlHelper
{
    private static readonly string[] AllowedDownloadPrefixes =
    {
        "magnet:",
        "http://",
        "https://",
        "ftp://",
        "ftps://",
        "ed2k://",
        "thunder://",
        "flashget://",
        "qqdl://"
    };

    public static string NormalizeServerUrl(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new ArgumentException("Zadejte adresu Synology NAS (např. https://192.168.1.50:5001).", nameof(raw));
        }

        string trimmed = raw.Trim();
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            bool looksLikeHttpsPort = trimmed.TrimEnd('/').EndsWith(":5001", StringComparison.Ordinal) ||
                                      trimmed.Contains(":5001/", StringComparison.Ordinal);
            trimmed = (looksLikeHttpsPort ? "https://" : "http://") + trimmed;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new ArgumentException("Adresa Synology NAS není platná. Použijte formát http:// nebo https://.", nameof(raw));
        }

        return trimmed.TrimEnd('/');
    }

    public static bool IsValidDownloadUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        foreach (string prefix in AllowedDownloadPrefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed.Length > prefix.Length;
            }
        }

        return false;
    }

    public static string SanitizeAsciiFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return "file.torrent";
        }

        string normalized = fileName.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);

        foreach (char c in normalized)
        {
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (c < 32 || c > 126 || c is '"' or '\\' or '/' or ':' or '*' or '?' or '<' or '>' or '|' or ';' or '\'')
            {
                builder.Append('_');
            }
            else
            {
                builder.Append(c);
            }
        }

        string result = builder.ToString().Trim();
        return string.IsNullOrEmpty(result) ? "file.torrent" : result;
    }
}
