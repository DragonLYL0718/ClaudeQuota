using QuotaRings.Core;

namespace QuotaRings.Tests;

public class FormatTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    public FormatTests() => Format.TimeZone = TimeZoneInfo.Utc;

    [Theory]
    [InlineData(18000, "5 小时", "5h")]
    [InlineData(86400, "今日", "Today")]
    [InlineData(604800, "本周", "Week")]
    [InlineData(2592000, "本月", "Month")]
    [InlineData(172800, "2 天", "2d")]
    [InlineData(0, "未知", "Unknown")]
    public void NamesWindows(double seconds, string zh, string en)
    {
        Assert.Equal(zh, Format.WindowName(seconds, AppLanguage.Zh));
        Assert.Equal(en, Format.WindowName(seconds, AppLanguage.En));
    }

    [Fact]
    public void FormatsPercentagesAndMoney()
    {
        Assert.Equal("38%", Format.Percent(37.5));
        Assert.Equal("—", Format.Percent(double.NaN));
        Assert.Equal("$4.20", Format.Money(4.2, "usd"));
        Assert.Equal("€120", Format.Money(120, "EUR"));
        Assert.Equal("CHF 1.00", Format.Money(1, "CHF"));
    }

    [Fact]
    public void FormatsResetTimes()
    {
        Assert.Equal("Resets in 2h 13m", Format.ResetPhrase(Now.AddMinutes(133), Now, AppLanguage.En));
        Assert.Equal("2小时13分钟后重置", Format.ResetPhrase(Now.AddMinutes(133), Now, AppLanguage.Zh));
        Assert.Equal("Resets in 2:13:05", Format.ResetPhrase(Now.AddSeconds(133 * 60 + 5), Now, AppLanguage.En, showSeconds: true));
        Assert.Equal("in 41m", Format.Countdown(Now.AddMinutes(41), Now, AppLanguage.En));
        // 2026-12-03 is a Thursday.
        Assert.Equal("Thu 09:00", Format.Countdown(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero), Now, AppLanguage.En));
        Assert.Equal("周四 09:00 重置", Format.ResetPhrase(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero), Now, AppLanguage.Zh));
        Assert.Equal("Not started", Format.Countdown(null, Now, AppLanguage.En));
        Assert.Equal("即将重置", Format.Countdown(Now, Now, AppLanguage.Zh));
    }

    [Fact]
    public void FormatsDurationsAndUpdates()
    {
        Assert.Equal("45 min", Format.Duration(45 * 60, AppLanguage.En));
        Assert.Equal("1:20", Format.Duration(80 * 60, AppLanguage.En));
        Assert.Equal("1d 6h", Format.Duration(30 * 3600, AppLanguage.En));
        Assert.Equal("4 天", Format.Duration(4 * 86400, AppLanguage.Zh));
        Assert.Equal("Updated just now", Format.Updated(Now, Now, AppLanguage.En));
        Assert.Equal("3 分钟前更新", Format.Updated(Now.AddMinutes(-3), Now, AppLanguage.Zh));
        Assert.Equal("2 h ago", Format.Updated(Now.AddHours(-2), Now, AppLanguage.En, @short: true));
        Assert.Equal("Updated 3m 12s ago", Format.Updated(Now.AddSeconds(-192), Now, AppLanguage.En, showSeconds: true));
    }
}

public class PaceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static AccountSnapshot Account(UsageWindow? primary, UsageWindow? secondary = null, AccountStatus status = AccountStatus.Ok,
                                           DateTimeOffset? updated = null) => new()
    {
        Id = "a", Name = "A", Status = status, Primary = primary, Secondary = secondary, UpdatedAt = updated ?? Now,
    };

    private static UsageWindow Window(double percent, double seconds, double remaining) =>
        new("", percent, Now.AddSeconds(remaining), seconds);

    [Fact]
    public void WarnsWhenTheRateRunsOutBeforeTheReset()
    {
        // Half the 5-hour window gone, 80% used: runs out in about 37 minutes.
        var pace = new PaceStatus(Account(Window(80, UsageWindow.FiveHours, 9000)), Now, AppLanguage.En);
        Assert.Equal(PaceKind.Fast, pace.Kind);
        Assert.Equal("5h runs out in ~37 min", pace.Text);
    }

    [Fact]
    public void ExhaustedWeekTakesPrecedence()
    {
        var pace = new PaceStatus(Account(Window(80, UsageWindow.FiveHours, 9000), Window(100, UsageWindow.Week, 86400)), Now, AppLanguage.Zh);
        Assert.Equal(PaceKind.Exhausted, pace.Kind);
        Assert.Equal("本周额度已用完", pace.Text);
        Assert.Equal(UsageWindow.Week, pace.WarningWindow!.Seconds);
    }

    [Fact]
    public void NoForecastFromStaleFailedOrEarlyData()
    {
        Assert.Equal(PaceKind.Normal, new PaceStatus(Account(Window(10, UsageWindow.FiveHours, 9000)), Now, AppLanguage.En).Kind);
        // Too early in the window to forecast.
        Assert.Equal(PaceKind.Normal, new PaceStatus(Account(Window(9, UsageWindow.FiveHours, 17000)), Now, AppLanguage.En).Kind);
        Assert.Equal(PaceKind.Unknown, new PaceStatus(Account(Window(80, UsageWindow.FiveHours, 9000), updated: Now.AddMinutes(-21)), Now, AppLanguage.En).Kind);
        Assert.Equal(PaceKind.Unknown, new PaceStatus(Account(Window(80, UsageWindow.FiveHours, 9000), status: AccountStatus.Error), Now, AppLanguage.En).Kind);
        Assert.Equal(PaceKind.Unknown, new PaceStatus(Account(null), Now, AppLanguage.En).Kind);
    }
}

public class DisplayTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PagesAreEvenlyFilled()
    {
        Assert.Equal([4, 3], Display.Pages(Enumerable.Range(0, 7).ToList(), 6).Select(p => p.Count));
        Assert.Equal([3, 3, 2], Display.Pages(Enumerable.Range(0, 8).ToList(), 3).Select(p => p.Count));
        Assert.Single(Display.Pages(Enumerable.Range(0, 4).ToList(), 4));
    }

    [Fact]
    public void WindowsAreDrawnShortestFirstWithFallbacks()
    {
        var weekOnly = new AccountSnapshot { Id = "a", Secondary = new UsageWindow("seven_day", 40, null, UsageWindow.Week) };
        Assert.Equal(40, weekOnly.DisplayPrimary()!.Percent);
        Assert.Null(weekOnly.DisplaySecondary());

        var modelsOnly = new AccountSnapshot { Id = "b", Models = [new("Opus", 10, null, UsageWindow.Week), new("Sonnet", 70, null, UsageWindow.Week)] };
        Assert.Equal("Sonnet", modelsOnly.DisplayPrimary()!.Label);

        var extraOnly = new AccountSnapshot { Id = "c", Extra = new ExtraUsage(5, 20, "USD") };
        Assert.Equal("extra_usage", extraOnly.DisplayPrimary()!.Label);
        Assert.Equal("Extra", extraOnly.DisplayPrimary()!.WindowLabel(AppLanguage.En));
    }

    [Fact]
    public void FreshnessReportsTheWorstStateAndOldestSuccess()
    {
        var ok = new AccountSnapshot { Id = "a", Primary = new UsageWindow("", 1, null, 18000), UpdatedAt = Now.AddMinutes(-2) };
        var older = ok with { Id = "b", UpdatedAt = Now.AddMinutes(-5) };
        var (oldest, state) = Display.Freshness([ok, older], Now);
        Assert.Equal(Now.AddMinutes(-5), oldest);
        Assert.Equal(AccountDisplayState.Current, state);
        Assert.Equal(AccountDisplayState.NeedsLogin, Display.Freshness([ok, new AccountSnapshot { Id = "c", Status = AccountStatus.NeedsLogin }], Now).State);
        Assert.Equal(AccountDisplayState.Stale, Display.Freshness([ok with { UpdatedAt = Now.AddMinutes(-20) }], Now).State);
    }
}
