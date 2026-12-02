using System.Text.Json.Serialization;

namespace QuotaRings.Core;

/// <summary>The AI services the app can read usage limits from.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Service>))]
public enum Service
{
    [JsonStringEnumMemberName("claude")] Claude,
    [JsonStringEnumMemberName("chatgpt")] ChatGpt,
}

public static class ServiceExtensions
{
    public static string DisplayName(this Service service) => service switch
    {
        Service.Claude => "Claude",
        _ => "ChatGPT",
    };
}

/// <summary>One usage window: the 5-hour session, the weekly limit, or a per-model limit.</summary>
public sealed record UsageWindow(string Label, double Percent, DateTimeOffset? ResetsAt, double Seconds)
{
    public const double FiveHours = 5 * 3600;
    public const double Week = 7 * 86400;
}

/// <summary>Pay-as-you-go "extra usage" spending, in currency units.</summary>
public sealed record ExtraUsage(double Used, double Limit, string Currency)
{
    [JsonIgnore]
    public double Percent => Limit > 0 ? Math.Min(100, Used / Limit * 100) : 0;
}

[JsonConverter(typeof(JsonStringEnumConverter<AccountStatus>))]
public enum AccountStatus
{
    [JsonStringEnumMemberName("ok")] Ok,
    [JsonStringEnumMemberName("needsLogin")] NeedsLogin,
    [JsonStringEnumMemberName("error")] Error,
}

public sealed record AccountSnapshot
{
    public required string Id { get; init; }
    public Service Service { get; init; }
    public string Name { get; init; } = "";
    public string? Plan { get; init; }
    public AccountStatus Status { get; init; }
    public string? Message { get; init; }
    /// <summary>The shorter window, drawn as the outer ring.</summary>
    public UsageWindow? Primary { get; init; }
    /// <summary>The longer window, drawn as the inner ring.</summary>
    public UsageWindow? Secondary { get; init; }
    public IReadOnlyList<UsageWindow> Models { get; init; } = [];
    public ExtraUsage? Extra { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }

    public static readonly TimeSpan StaleInterval = TimeSpan.FromMinutes(20);

    [JsonIgnore] public bool HasData => Primary is not null || Secondary is not null;

    /// <summary>"Claude Max", "ChatGPT Plus".</summary>
    [JsonIgnore] public string Product => Plan is null ? Service.DisplayName() : $"{Service.DisplayName()} {Plan}";

    /// <summary>The highest usage shown for this account.</summary>
    [JsonIgnore]
    public double PeakPercent => new[]
    {
        Primary?.Percent ?? 0, Secondary?.Percent ?? 0,
        Models.Count == 0 ? 0 : Models.Max(m => m.Percent), Extra?.Percent ?? 0,
    }.Max();

    public bool IsStale(DateTimeOffset now) => UpdatedAt is not { } updated || now - updated >= StaleInterval;
}

/// <summary>The latest numbers, cached on disk so the widgets have something to show at startup.</summary>
public sealed record QuotaSnapshot
{
    public IReadOnlyList<AccountSnapshot> Accounts { get; init; } = [];
    public DateTimeOffset GeneratedAt { get; init; }
}

public sealed record AccountConfig
{
    public required Guid Id { get; init; }
    public Service Service { get; init; }
    public string Name { get; init; } = "";
    /// <summary>The organization (Claude) or account (ChatGPT) the login belongs to.</summary>
    public string? RemoteId { get; init; }
    public string? Plan { get; init; }
}

/// <summary>Who is logged in to a web session.</summary>
public sealed record ServiceAccount(string Id, string? Plan);

/// <summary>The usage numbers read from a service.</summary>
public sealed record ServiceUsage
{
    public string? Plan { get; init; }
    public UsageWindow? Primary { get; init; }
    public UsageWindow? Secondary { get; init; }
    public IReadOnlyList<UsageWindow> Models { get; init; } = [];
    public ExtraUsage? Extra { get; init; }
}

public sealed record AccountFetchResult(ServiceAccount? Account, ServiceUsage Usage);
