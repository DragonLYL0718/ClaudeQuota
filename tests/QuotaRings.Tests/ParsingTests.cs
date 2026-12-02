using QuotaRings.Core;
using QuotaRings.Core.Services;

namespace QuotaRings.Tests;

public class ClaudeParsingTests
{
    [Fact]
    public void ParsesWindowsModelsAndExtraUsage()
    {
        var usage = ClaudeClient.ParseUsage("""
            {
              "five_hour": { "utilization": 37, "resets_at": "2026-12-01T12:00:00.123456+00:00" },
              "seven_day": { "utilization": "62%", "resets_at": "2026-12-04T00:00:00Z" },
              "seven_day_opus": { "utilization": 0, "resets_at": null },
              "seven_day_sonnet": { "utilization": 22, "resets_at": null },
              "limits": [ { "kind": "weekly_scoped", "percent": 81, "scope": { "model": { "display_name": "Fable" } } },
                          { "kind": "other", "percent": 5 } ],
              "extra_usage": { "is_enabled": true, "monthly_limit": 2000, "used_credits": 420, "currency": "USD" }
            }
            """);
        Assert.Equal(37, usage.Primary!.Percent);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 12, 0, 0, 123, TimeSpan.Zero).AddTicks(4560), usage.Primary.ResetsAt);
        Assert.Equal(UsageWindow.FiveHours, usage.Primary.Seconds);
        Assert.Equal(62, usage.Secondary!.Percent);
        // Unused legacy windows are dropped; the known models come first in a fixed order.
        Assert.Equal(["Fable", "Sonnet"], usage.Models.Select(m => m.Label));
        Assert.Equal(new ExtraUsage(4.2, 20, "USD"), usage.Extra);
    }

    [Theory]
    [InlineData("""{ "five_hour": { "utilization": 101 } }""")]
    [InlineData("""{ "five_hour": { "utilization": true } }""")]
    [InlineData("""{ "five_hour": { "utilization": 10, "resets_at": "tomorrow" } }""")]
    [InlineData("""{ "error": { "type": "x" }, "five_hour": null }""")]
    [InlineData("""{ "something": 1 }""")]
    [InlineData("""[]""")]
    [InlineData("""<html>""")]
    [InlineData("""{ "extra_usage": { "is_enabled": "yes" } }""")]
    public void RejectsUnexpectedUsage(string body)
    {
        var error = Assert.Throws<ServiceException>(() => ClaudeClient.ParseUsage(body));
        Assert.Equal(ServiceErrorKind.BadResponse, error.Kind);
    }

    [Fact]
    public void UncappedExtraUsageHasNoBar()
    {
        var usage = ClaudeClient.ParseUsage("""{ "five_hour": null, "extra_usage": { "is_enabled": true, "monthly_limit": null, "used_credits": 100 } }""");
        Assert.Null(usage.Primary);
        Assert.Null(usage.Extra);
    }

    [Fact]
    public void PicksTheSubscriptionOrganization()
    {
        var orgs = ClaudeClient.ParseOrganizations("""
            [ { "uuid": "api", "capabilities": ["api"] },
              { "uuid": "free", "capabilities": ["chat"] },
              { "uuid": "max", "capabilities": ["chat", "claude_max"], "rate_limit_tier": "default_claude_max_20x" } ]
            """);
        var picked = ClaudeClient.Pick(orgs)!;
        Assert.Equal("max", picked.Id);
        Assert.Equal("Max 20×", picked.Plan);
        Assert.Equal("api", ClaudeClient.Pick(orgs.Take(1).ToList())!.Id);
    }

    [Fact]
    public void ForbiddenIsOnlyLoggedOutWithAnAuthenticationCode()
    {
        Assert.Equal(ServiceErrorKind.LoggedOut, Assert.Throws<ServiceException>(() =>
            ServiceClients.Check("claude.ai", new WebResponse(401, ""))).Kind);
        Assert.Equal(ServiceErrorKind.LoggedOut, Assert.Throws<ServiceException>(() =>
            ServiceClients.Check("claude.ai", new WebResponse(403, """{"error":{"type":"authentication_error"}}"""))).Kind);
        Assert.Equal(ServiceErrorKind.LoggedOut, Assert.Throws<ServiceException>(() =>
            ServiceClients.Check("claude.ai", new WebResponse(403, """{"type":"error","error":{"type":"permission_error","message":"Invalid authorization","details":{"error_code":"account_session_invalid"}}}"""))).Kind);
        Assert.Equal(ServiceErrorKind.Http, Assert.Throws<ServiceException>(() =>
            ServiceClients.Check("claude.ai", new WebResponse(403, """{"type":"error","error":{"type":"permission_error"}}"""))).Kind);
        var challenge = Assert.Throws<ServiceException>(() => ServiceClients.Check("claude.ai", new WebResponse(403, "<html>")));
        Assert.Equal(ServiceErrorKind.Http, challenge.Kind);
        Assert.Equal(403, challenge.Status);
        ServiceClients.Check("claude.ai", new WebResponse(204, ""));
    }

    [Fact]
    public async Task FetchUsesThePreferredOrganization()
    {
        var page = new FakePage(path => path switch
        {
            "/api/organizations" => new WebResponse(200, """[{"uuid":"a","capabilities":["chat","claude_pro"]},{"uuid":"b","capabilities":["chat"]}]"""),
            "/api/organizations/b/usage" => new WebResponse(200, """{"five_hour":{"utilization":5}}"""),
            _ => new WebResponse(404, ""),
        });
        var result = await new ClaudeClient().FetchAsync(page, "b");
        Assert.Equal("b", result.Account!.Id);
        Assert.Equal(5, result.Usage.Primary!.Percent);
    }

    [Fact]
    public async Task LoggedOutOrganizationsMeanNoAccount()
    {
        var page = new FakePage(_ => new WebResponse(401, ""));
        Assert.Null(await new ClaudeClient().AccountAsync(page));
        var error = await Assert.ThrowsAsync<ServiceException>(() => new ClaudeClient().FetchAsync(page, null));
        Assert.Equal(ServiceErrorKind.LoggedOut, error.Kind);
    }

    [Fact]
    public void UnwrapsMailClientRedirects()
    {
        var client = new ClaudeClient();
        var inner = "https://claude.ai/magic-link#abc";
        Assert.Equal(new Uri(inner), client.LoginUrl("https://www.google.com/url?q=" + Uri.EscapeDataString(inner) + "&sa=D"));
        Assert.Equal(new Uri(inner), client.LoginUrl("  " + inner + " "));
        Assert.Null(client.LoginUrl("javascript:alert(1)"));
        Assert.True(client.Owns(new Uri("https://www.claude.ai/x")));
        Assert.False(client.Owns(new Uri("https://evilclaude.ai/x")));
    }
}

public class ChatGptParsingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ParsesBothWindows()
    {
        var usage = ChatGptClient.ParseUsage("""
            { "plan_type": "plus", "rate_limit": {
                "primary_window": { "used_percent": 12, "reset_at": 1796083200, "limit_window_seconds": 18000 },
                "secondary_window": { "used_percent": 30.5, "reset_after_seconds": 3600 } } }
            """, Now);
        Assert.Equal("Plus", usage.Plan);
        Assert.Equal(12, usage.Primary!.Percent);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796083200), usage.Primary.ResetsAt);
        Assert.Equal(30.5, usage.Secondary!.Percent);
        Assert.Equal(Now.AddHours(1), usage.Secondary.ResetsAt);
        Assert.Equal(UsageWindow.Week, usage.Secondary.Seconds);
    }

    [Fact]
    public void AcceptsMillisecondsAndEmptyLimits()
    {
        var usage = ChatGptClient.ParseUsage("""{ "rate_limit": { "primary_window": { "used_percent": 1, "reset_at": 1796083200000 } } }""", Now);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796083200), usage.Primary!.ResetsAt);
        var empty = ChatGptClient.ParseUsage("""{ "plan_type": "free", "rate_limit": null }""", Now);
        Assert.Null(empty.Primary);
        Assert.Equal("Free", empty.Plan);
    }

    [Theory]
    [InlineData("""{ "rate_limit": null }""")]
    [InlineData("""{ "rate_limit": {} }""")]
    [InlineData("""{ "plan_type": "plus" }""")]
    [InlineData("""{ "rate_limit": { "primary_window": { "used_percent": -1 } } }""")]
    [InlineData("""{ "rate_limit": { "primary_window": { "used_percent": 1, "limit_window_seconds": 0 } } }""")]
    public void RejectsUnexpectedUsage(string body) =>
        Assert.Equal(ServiceErrorKind.BadResponse, Assert.Throws<ServiceException>(() => ChatGptClient.ParseUsage(body, Now)).Kind);

    [Fact]
    public void ReadsTheAccountFromTheAccessToken()
    {
        static string B64(string s) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var token = "x." + B64("""{"https://api.openai.com/auth":{"chatgpt_account_id":"acc","chatgpt_plan_type":"pro"}}""") + ".y";
        var claims = ChatGptClient.AuthClaims(token)!;
        Assert.Equal("acc", Json.String(claims["chatgpt_account_id"]));
        Assert.Null(ChatGptClient.AuthClaims("garbage"));
        Assert.Equal(token, ChatGptClient.ParseSession($$"""{"accessToken":"{{token}}"}"""));
        Assert.Null(ChatGptClient.ParseSession("{}"));
        Assert.Equal("Enterprise", ChatGptClient.PlanName("ENTERPRISE"));
        Assert.Equal("Pro Lite", ChatGptClient.PlanName("prolite"));
        Assert.Equal("Something", ChatGptClient.PlanName("something"));
    }
}

internal sealed class FakePage(Func<string, WebResponse> respond) : IWebPage
{
    public List<(string Path, IReadOnlyDictionary<string, string>? Headers)> Requests { get; } = [];

    public Task<WebResponse> GetAsync(string path, IReadOnlyDictionary<string, string>? headers = null, CancellationToken cancellationToken = default)
    {
        Requests.Add((path, headers));
        return Task.FromResult(respond(path));
    }
}
