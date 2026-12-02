using System.Text.Json;
using System.Text.Json.Nodes;

namespace QuotaRings.Core.Services;

/// <summary>claude.ai: the organization list identifies the account, <c>/api/organizations/{org}/usage</c> has the limits.</summary>
public sealed class ClaudeClient : IServiceClient
{
    public sealed record Organization(string Id, string? Plan, IReadOnlyList<string> Capabilities);

    public Service Service => Service.Claude;
    public string Host => "claude.ai";
    public Uri LoginUrl { get; } = new("https://claude.ai/login");
    public Uri OriginUrl { get; } = new("https://claude.ai/api/organizations");
    public string SessionCookie => "sessionKey";

    public async Task<ServiceAccount?> AccountAsync(IWebPage page, CancellationToken cancellationToken = default) =>
        Pick(await OrganizationsAsync(page, cancellationToken)) is { } org ? new ServiceAccount(org.Id, org.Plan) : null;

    private async Task<IReadOnlyList<Organization>> OrganizationsAsync(IWebPage page, CancellationToken cancellationToken)
    {
        var response = await page.GetAsync("/api/organizations", null, cancellationToken);
        try { ServiceClients.Check(Host, response); }
        catch (ServiceException e) when (e.Kind == ServiceErrorKind.LoggedOut) { return []; }
        return ParseOrganizations(response.Body);
    }

    public async Task<AccountFetchResult> FetchAsync(IWebPage page, string? preferredAccountId, CancellationToken cancellationToken = default)
    {
        var organizations = await OrganizationsAsync(page, cancellationToken);
        var organization = organizations.FirstOrDefault(o => o.Id == preferredAccountId) ?? Pick(organizations)
                           ?? throw ServiceException.LoggedOut();
        var response = await page.GetAsync($"/api/organizations/{Uri.EscapeDataString(organization.Id)}/usage", null, cancellationToken);
        ServiceClients.Check(Host, response);
        return new AccountFetchResult(new ServiceAccount(organization.Id, organization.Plan), ParseUsage(response.Body));
    }

    // Organizations

    public static IReadOnlyList<Organization> ParseOrganizations(string body)
    {
        JsonArray? array;
        try { array = JsonNode.Parse(body) as JsonArray; }
        catch (JsonException) { array = null; }
        if (array is null) throw ServiceException.Bad("claude.ai");
        return array.Select(node =>
        {
            if (node is not JsonObject org) throw ServiceException.Bad("claude.ai");
            var id = Json.String(org["uuid"]) ?? Json.String(org["id"]);
            if (string.IsNullOrEmpty(id)) throw ServiceException.Bad("claude.ai");
            var capabilities = (org["capabilities"] as JsonArray)?.Select(Json.String).OfType<string>().ToList() ?? [];
            return new Organization(id, PlanName(capabilities, Json.String(org["rate_limit_tier"])), capabilities);
        }).ToList();
    }

    /// <summary>Prefers the organization that holds the Claude subscription.</summary>
    public static Organization? Pick(IReadOnlyList<Organization> orgs) =>
        orgs.FirstOrDefault(o => o.Capabilities.Contains("chat") && o.Plan is not null)
        ?? orgs.FirstOrDefault(o => o.Capabilities.Contains("chat"))
        ?? orgs.FirstOrDefault();

    public static string? PlanName(IEnumerable<string> capabilities, string? tier)
    {
        var text = string.Join(" ", capabilities.Append(tier ?? "")).ToLowerInvariant();
        if (text.Contains("enterprise")) return "Enterprise";
        if (text.Contains("raven") || text.Contains("team")) return "Team";
        if (text.Contains("max_20x")) return "Max 20×";
        if (text.Contains("max_5x")) return "Max 5×";
        if (text.Contains("max")) return "Max";
        if (text.Contains("pro")) return "Pro";
        return null;
    }

    // Usage

    public static ServiceUsage ParseUsage(string body)
    {
        const string host = "claude.ai";
        var json = Json.Object(body, host);
        string[] knownKeys = ["five_hour", "seven_day", "seven_day_fable", "seven_day_opus", "seven_day_sonnet",
                              "seven_day_omelette", "limits", "extra_usage"];
        if (!knownKeys.Any(json.ContainsKey) || json["error"] is not null) throw ServiceException.Bad(host);

        DateTimeOffset? ResetDate(JsonNode? raw)
        {
            if (Json.IsMissing(raw)) return null;
            return Json.Date(raw) ?? throw ServiceException.Bad(host);
        }

        UsageWindow? Window(string key, string label, double seconds)
        {
            if (Json.IsMissing(json[key])) return null;
            if (json[key] is not JsonObject obj || Json.Number(obj["utilization"], 0, 100) is not { } percent)
                throw ServiceException.Bad(host);
            return new UsageWindow(label, percent, ResetDate(obj["resets_at"]), seconds);
        }

        // Per-model weekly limits: older responses use seven_day_<model>, newer ones a `limits` array.
        var models = new Dictionary<string, UsageWindow>();
        foreach (var (key, label) in new[] { ("seven_day_fable", "Fable"), ("seven_day_opus", "Opus"),
                                             ("seven_day_sonnet", "Sonnet"), ("seven_day_omelette", "Design") })
        {
            if (Window(key, label, UsageWindow.Week) is { } found && (found.Percent > 0 || found.ResetsAt is not null))
                models[label.ToLowerInvariant()] = found;
        }
        if (!Json.IsMissing(json["limits"]))
        {
            if (json["limits"] is not JsonArray limits) throw ServiceException.Bad(host);
            foreach (var item in limits)
            {
                if (item is not JsonObject limit || Json.String(limit["kind"]) != "weekly_scoped") continue;
                if (Json.Number(limit["percent"] ?? limit["utilization"], 0, 100) is not { } percent)
                    throw ServiceException.Bad(host);
                var model = (limit["scope"] as JsonObject)?["model"] as JsonObject;
                var name = Json.String(model?["display_name"]) ?? Json.String(model?["id"]) ?? "Model";
                models[name.ToLowerInvariant()] = new UsageWindow(name, percent, ResetDate(limit["resets_at"]), UsageWindow.Week);
            }
        }
        string[] order = ["fable", "opus", "sonnet", "design"];
        int Rank(UsageWindow w) { var i = Array.IndexOf(order, w.Label.ToLowerInvariant()); return i < 0 ? order.Length : i; }
        var sortedModels = models.Values.OrderBy(Rank).ThenBy(w => w.Label, StringComparer.Ordinal).ToList();

        // Extra usage amounts are reported in cents.
        ExtraUsage? extra = null;
        if (!Json.IsMissing(json["extra_usage"]))
        {
            if (json["extra_usage"] is not JsonObject spend || Json.Bool(spend["is_enabled"]) is not { } enabled)
                throw ServiceException.Bad(host);
            if (enabled)
            {
                // A null/zero monthly limit denotes uncapped extra usage; there is no bounded bar.
                var limit = Json.IsMissing(spend["monthly_limit"]) ? 0 : Json.Number(spend["monthly_limit"], 0, 1e12);
                var used = Json.IsMissing(spend["used_credits"]) ? 0 : Json.Number(spend["used_credits"], 0, 1e12);
                if (limit is null || used is null) throw ServiceException.Bad(host);
                if (limit > 0) extra = new ExtraUsage(used.Value / 100, limit.Value / 100, Json.String(spend["currency"]) ?? "USD");
            }
        }

        return new ServiceUsage
        {
            Primary = Window("five_hour", "five_hour", UsageWindow.FiveHours),
            Secondary = Window("seven_day", "seven_day", UsageWindow.Week),
            Models = sortedModels,
            Extra = extra,
        };
    }
}
