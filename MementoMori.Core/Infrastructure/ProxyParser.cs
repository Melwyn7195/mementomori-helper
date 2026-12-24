using System.Net;

namespace MementoMori.Api.Infrastructure;

/// <summary>
/// Parses and redacts per-account HTTP/SOCKS5 proxy URIs.
/// </summary>
public static class ProxyParser
{
    public static (WebProxy? Proxy, string? Redacted) Parse(string? proxyString)
    {
        if (string.IsNullOrWhiteSpace(proxyString))
        {
            return (null, null);
        }

        var uri = ParseAndValidateUri(proxyString);
        var baseUri = new UriBuilder(uri.Scheme, uri.Host, uri.Port).Uri;
        var webProxy = new WebProxy(baseUri);

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var (user, password) = SplitUserInfo(uri.UserInfo);
            webProxy.Credentials = new NetworkCredential(user, password);
        }

        return (webProxy, FormatRedacted(uri));
    }

    public static string? Normalize(string? proxyString)
    {
        if (string.IsNullOrWhiteSpace(proxyString))
        {
            return null;
        }

        ParseAndValidateUri(proxyString);
        var trimmed = proxyString.Trim();
        return trimmed.Contains("://", StringComparison.Ordinal) ? trimmed : $"http://{trimmed}";
    }

    public static string Redact(string? proxyString)
    {
        if (string.IsNullOrWhiteSpace(proxyString))
        {
            return "(direct)";
        }

        try
        {
            var uri = ParseAndValidateUri(proxyString);
            return FormatRedacted(uri);
        }
        catch
        {
            return "(invalid-proxy)";
        }
    }

    private static Uri ParseAndValidateUri(string proxyString)
    {
        var trimmed = proxyString.Trim();
        var candidate = trimmed.Contains("://", StringComparison.Ordinal) ? trimmed : $"http://{trimmed}";

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException(
                "Invalid proxy format. Expected http://[user:pass@]host:port or socks5://[user:pass@]host:port.",
                nameof(proxyString));
        }

        var scheme = uri.Scheme.ToLowerInvariant();
        if (scheme is not ("http" or "socks5"))
        {
            throw new ArgumentException(
                $"Unsupported proxy scheme '{uri.Scheme}'. Only http:// and socks5:// are supported.",
                nameof(proxyString));
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new ArgumentException("Proxy host is missing.", nameof(proxyString));
        }

        if (uri.Port is <= 0 or > 65535)
        {
            throw new ArgumentException("Proxy port is missing or invalid.", nameof(proxyString));
        }

        return uri;
    }

    private static (string User, string Password) SplitUserInfo(string userInfo)
    {
        var colonIndex = userInfo.IndexOf(':');
        if (colonIndex < 0)
        {
            return (Uri.UnescapeDataString(userInfo), string.Empty);
        }

        var user = Uri.UnescapeDataString(userInfo[..colonIndex]);
        var password = Uri.UnescapeDataString(userInfo[(colonIndex + 1)..]);
        return (user, password);
    }

    private static string FormatRedacted(Uri uri)
    {
        var scheme = uri.Scheme.ToLowerInvariant();
        if (string.IsNullOrEmpty(uri.UserInfo))
        {
            return $"{scheme}://{uri.Host}:{uri.Port}";
        }

        var colonIndex = uri.UserInfo.IndexOf(':');
        var userPart = colonIndex >= 0 ? uri.UserInfo[..colonIndex] : uri.UserInfo;
        return $"{scheme}://{userPart}:***@{uri.Host}:{uri.Port}";
    }
}
