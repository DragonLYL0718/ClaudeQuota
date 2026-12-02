using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace QuotaRings.Core.Services;

/// <summary>chatgpt.com: the web session hands out an access token, which reads the Codex usage limits
/// (a 5-hour and a weekly window) from the same private endpoint the Codex CLI uses.</summary>
public sealed class ChatGptClient : IServiceClient
{
    public Service Service => Service.ChatGpt;
    public string Host => "chatgpt.com";
    public Uri LoginUrl { get; } = new("https://chatgpt.com/auth/login");
    public Uri OriginUrl { get; } = new("https://chatgpt.com/api/auth/session");
    /// <summary>May be split into <c>.0</c>, <c>.1</c>… when it is large.</summary>
    public string SessionCookie => "__Secure-next-auth.session-token";

    public async Task<ServiceAccount?> AccountAsync(IWebPage page, CancellationToken cancellationToken = default) =>
        await AccessTokenAsync(page, cancellationToken) is { } token ? AccountFrom(token) : null;

    public async Task<AccountFetchResult> FetchAsync(IWebPage page, string? preferredAccountId, CancellationToken cancellationToken = default)
    {
        var token = await AccessTokenAsync(page, cancellationToken) ?? throw ServiceException.LoggedOut();
        var account = AccountFrom(token);
        var headers = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" };
        if (account.Id.Length > 0) headers["ChatGPT-Account-Id"] = account.Id;
        var response = await page.GetAsync("/backend-api/wham/usage", headers, cancellationToken);
        ServiceClients.Check(Host, response);
        return new AccountFetchResult(account, ParseUsage(response.Body, DateTimeOffset.UtcNow));
    }

    /// <summary>Null when the web session isn't logged in.</summary>
    private async Task<string?> AccessTokenAsync(IWebPage page, CancellationToken cancellationToken)
    {
        var response = await page.GetAsync("/api/auth/session", null, cancellationToken);
        try { ServiceClients.Check(Host, response); }
        catch (ServiceException e) when (e.Kind == ServiceErrorKind.LoggedOut) { return null; }
        return ParseSession(response.Body);
    }

    private static ServiceAccount AccountFrom(string token)
    {
        var claims = AuthClaims(token);
        return new ServiceAccount(Json.String(claims?["chatgpt_account_id"]) ?? "", PlanName(Json.String(claims?["chatgpt_plan_type"])));
    }

    // Parsing

    public static string? ParseSession(string body)
    {
        var json = Json.Object(body, "chatgpt.com");
        if (json.Count == 0) return null;
        var token = Json.String(json["accessToken"]);
        if (string.IsNullOrEmpty(token)) throw ServiceException.Bad("chatgpt.com");
        return token;
    }

    /// <summary>The <c>https://api.openai.com/auth</c> claim of the access token (a JWT).</summary>
    public static JsonObject? AuthClaims(string token)
    {
        var parts = token.Split('.');
        if (parts.Length < 2) return null;
        var base64 = parts[1].Replace('-', '+').Replace('_', '/');
        base64 += new string('=', (4 - base64.Length % 4) % 4);
        try
        {
            var payload = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(base64))) as JsonObject;
            return payload?["https://api.openai.com/auth"] as JsonObject;
        }
        catch (Exception e) when (e is FormatException or JsonException) { return null; }
    }

    public static string? PlanName(string? type)
    {
        if (string.IsNullOrEmpty(type)) return null;
        var names = new Dictionary<string, string>
        {
            ["plus"] = "Plus", ["pro"] = "Pro", ["team"] = "Team", ["business"] = "Business",
            ["enterprise"] = "Enterprise", ["edu"] = "Edu", ["free"] = "Free", ["go"] = "Go",
            ["prolite"] = "Pro Lite", ["pro_lite"] = "Pro Lite",
        };
        return names.TryGetValue(type.ToLowerInvariant(), out var name)
            ? name : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(type.ToLowerInvariant());
    }

    public static ServiceUsage ParseUsage(string body, DateTimeOffset now)
    {
        const string host = "chatgpt.com";
        var json = Json.Object(body, host);
        if (!json.ContainsKey("rate_limit") || json["error"] is not null) throw ServiceException.Bad(host);
        // An explicitly empty response still names its supported window fields.
        JsonObject limits;
        if (json["rate_limit"] is null)
        {
            if (Json.String(json["plan_type"]) is null) throw ServiceException.Bad(host);
            limits = new JsonObject { ["primary_window"] = null, ["secondary_window"] = null };
        }
        else
        {
            if (json["rate_limit"] is not JsonObject value
                || !(value.ContainsKey("primary_window") || value.ContainsKey("secondary_window")))
                throw ServiceException.Bad(host);
            limits = value;
        }

        UsageWindow? Window(string key, double fallbackSeconds)
        {
            if (Json.IsMissing(limits[key])) return null;
            if (limits[key] is not JsonObject obj || Json.Number(obj["used_percent"], 0, 100) is not { } percent)
                throw ServiceException.Bad(host);
            DateTimeOffset? reset = null;
            if (!Json.IsMissing(obj["reset_at"]))
            {
                if (Json.Number(obj["reset_at"], 0, 253402300799000) is not { } at) throw ServiceException.Bad(host);
                // Seconds since 1970, or milliseconds in some responses.
                if (at > 0) reset = DateTimeOffset.UnixEpoch.AddSeconds(at > 1e10 ? at / 1000 : at);
            }
            if (reset is null && !Json.IsMissing(obj["reset_after_seconds"]))
            {
                if (Json.Number(obj["reset_after_seconds"], 0, 366 * 86400) is not { } after) throw ServiceException.Bad(host);
                reset = now.AddSeconds(after);
            }
            var seconds = Json.IsMissing(obj["limit_window_seconds"]) ? fallbackSeconds
                : Json.Number(obj["limit_window_seconds"], 1, 366 * 86400) ?? throw ServiceException.Bad(host);
            return new UsageWindow(key, percent, reset, seconds);
        }

        return new ServiceUsage
        {
            Plan = PlanName(Json.String(json["plan_type"])),
            Primary = Window("primary_window", UsageWindow.FiveHours),
            Secondary = Window("secondary_window", UsageWindow.Week),
        };
    }
}
