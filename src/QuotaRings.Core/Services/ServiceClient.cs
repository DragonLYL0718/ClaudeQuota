using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace QuotaRings.Core.Services;

public enum ServiceErrorKind { LoggedOut, Timeout, BadResponse, Http }

public sealed class ServiceException(ServiceErrorKind kind, string host = "", int status = 0)
    : Exception(Describe(kind, host, status))
{
    public ServiceErrorKind Kind { get; } = kind;
    public string Host { get; } = host;
    public int Status { get; } = status;

    private static string Describe(ServiceErrorKind kind, string host, int status) => kind switch
    {
        ServiceErrorKind.LoggedOut => Lang.Tr("登录已失效", "Logged out"),
        ServiceErrorKind.Timeout => Lang.Tr($"连接 {host} 超时", $"{host} took too long to respond"),
        ServiceErrorKind.BadResponse => Lang.Tr($"{host} 返回了无法识别的内容", $"{host} sent an unexpected response"),
        _ => Lang.Tr($"{host} 返回错误 {status}", $"{host} returned error {status}"),
    };

    public static ServiceException LoggedOut() => new(ServiceErrorKind.LoggedOut);
    public static ServiceException Bad(string host) => new(ServiceErrorKind.BadResponse, host);
    public static ServiceException TimedOut(string host) => new(ServiceErrorKind.Timeout, host);
}

public sealed record WebResponse(int Status, string Body);

/// <summary>A page loaded on the service's own origin, so requests carry the logged-in session.</summary>
public interface IWebPage
{
    Task<WebResponse> GetAsync(string path, IReadOnlyDictionary<string, string>? headers = null,
                               CancellationToken cancellationToken = default);
}

/// <summary>What the app needs to know about one service's website to log in and read usage.</summary>
public interface IServiceClient
{
    Service Service { get; }
    string Host { get; }
    /// <summary>The page the login window opens.</summary>
    Uri LoginUrl { get; }
    /// <summary>A light page on the service's origin; usage requests run from it.</summary>
    Uri OriginUrl { get; }
    /// <summary>Name prefix of the cookie that appears once logged in.</summary>
    string SessionCookie { get; }
    /// <summary>The logged-in account, or null when this page isn't logged in.</summary>
    Task<ServiceAccount?> AccountAsync(IWebPage page, CancellationToken cancellationToken = default);
    Task<AccountFetchResult> FetchAsync(IWebPage page, string? preferredAccountId, CancellationToken cancellationToken = default);
}

public static class ServiceClients
{
    public static IServiceClient For(Service service) => service switch
    {
        Service.Claude => new ClaudeClient(),
        _ => new ChatGptClient(),
    };

    public static bool Owns(this IServiceClient client, Uri? url)
    {
        var name = url?.Host.ToLowerInvariant();
        if (string.IsNullOrEmpty(name)) return false;
        return name == client.Host || name.EndsWith("." + client.Host, StringComparison.Ordinal);
    }

    /// <summary>A generic 403 may be a challenge or a permissions error, not an expired session.</summary>
    public static void Check(string host, WebResponse response)
    {
        if (response.Status == 401) throw ServiceException.LoggedOut();
        if (response.Status == 403 && Json.TryObject(response.Body) is { } json)
        {
            var error = json["error"] as JsonObject ?? json["detail"] as JsonObject ?? json;
            var code = Json.String(error["code"]) ?? Json.String(error["type"]) ?? "";
            // claude.ai answers a missing or expired session with a permission error naming it.
            var detail = Json.String((error["details"] as JsonObject)?["error_code"]) ?? "";
            string[] loggedOut = ["authentication_error", "invalid_token", "token_expired", "session_expired", "unauthenticated",
                                  "account_session_invalid"];
            if (loggedOut.Contains(code) || loggedOut.Contains(detail)) throw ServiceException.LoggedOut();
        }
        if (response.Status is < 200 or >= 300) throw new ServiceException(ServiceErrorKind.Http, host, response.Status);
    }

    /// <summary>Accepts the link itself, or a mail-client redirect (Gmail, Outlook) wrapped around it.</summary>
    public static Uri? LoginUrl(this IServiceClient client, string text)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var url) || (url.Scheme != "https" && url.Scheme != "http"))
            return null;
        if (client.Owns(url)) return url;
        foreach (var part in url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pieces = part.Split('=', 2);
            if (pieces.Length != 2) continue;
            if (!new[] { "q", "url", "u", "target" }.Contains(pieces[0].ToLowerInvariant())) continue;
            if (Uri.TryCreate(Uri.UnescapeDataString(pieces[1].Replace('+', ' ')), UriKind.Absolute, out var inner) && client.Owns(inner))
                return inner;
        }
        return url;
    }
}

/// <summary>Accept numeric strings used by the APIs, but never boolean or non-finite numbers.</summary>
public static class Json
{
    public static JsonObject? TryObject(string text)
    {
        try { return JsonNode.Parse(text) as JsonObject; }
        catch (JsonException) { return null; }
    }

    public static JsonObject Object(string text, string host) => TryObject(text) ?? throw ServiceException.Bad(host);

    public static bool IsMissing(JsonNode? node) => node is null;

    public static string? String(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    public static bool? Bool(JsonNode? node) => node?.GetValueKind() switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    public static double? Number(JsonNode? node)
    {
        double? result = null;
        switch (node?.GetValueKind())
        {
            case JsonValueKind.Number:
                result = node.GetValue<double>();
                break;
            case JsonValueKind.String:
                var text = node.GetValue<string>().Trim();
                if (text.EndsWith('%')) text = text[..^1].Trim();
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) result = parsed;
                break;
        }
        return result is { } r && double.IsFinite(r) ? r : null;
    }

    public static double? Number(JsonNode? node, double min, double max) =>
        Number(node) is { } n && n >= min && n <= max ? n : null;

    public static DateTimeOffset? Date(JsonNode? node)
    {
        if (String(node) is not { } text || !text.Contains('T')) return null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date : null;
    }
}
