namespace QuotaRings.Core;

public enum PaceKind { Normal, Fast, Exhausted, Unknown }

/// <summary>A forecast is only meaningful while the underlying observation is current.</summary>
public sealed class PaceStatus
{
    public PaceKind Kind { get; }
    public string Text { get; }
    /// <summary>The same window used by the pace warning, so its reset stays in sync.</summary>
    public UsageWindow? WarningWindow { get; }

    public PaceStatus(AccountSnapshot account, DateTimeOffset now, AppLanguage lang)
    {
        if (account.Status != AccountStatus.Ok || !account.HasData || account.IsStale(now))
        {
            Kind = PaceKind.Unknown;
            Text = lang.Pick("暂无法预测", "Forecast unavailable");
            return;
        }
        var windows = new[] { account.Primary, account.Secondary }.OfType<UsageWindow>()
            .Where(w => w.ResetsAt is { } r && (r - now).TotalSeconds > 0 && w.Seconds > 0).ToList();
        // Inspect every limit before forecasting: a depleted weekly window takes precedence
        // over a fast, but still available, five-hour window.
        if (windows.FirstOrDefault(w => w.Percent >= 100) is { } exhausted)
        {
            var name = Format.WindowName(exhausted.Seconds, lang);
            Kind = PaceKind.Exhausted;
            Text = lang.Pick($"{name}额度已用完", $"{name} limit used up");
            WarningWindow = exhausted;
            return;
        }
        var forecasts = new List<(UsageWindow Window, double SecondsToFull)>();
        foreach (var window in windows)
        {
            var remaining = (window.ResetsAt!.Value - now).TotalSeconds;
            var elapsed = window.Seconds - remaining;
            if (!(elapsed > window.Seconds * 0.1) || !(window.Percent > 0)) continue;
            var secondsToFull = (100 - window.Percent) / (window.Percent / elapsed);
            if (!double.IsFinite(secondsToFull) || !(secondsToFull < remaining)) continue;
            forecasts.Add((window, secondsToFull));
        }
        if (forecasts.Count > 0)
        {
            var (window, secondsToFull) = forecasts.MinBy(f => f.SecondsToFull);
            var name = Format.WindowName(window.Seconds, lang);
            var duration = Format.Duration(secondsToFull, lang);
            var joiner = char.IsDigit(duration[^1]) ? " " : "";
            Kind = PaceKind.Fast;
            Text = lang.Pick($"{name}约 {duration}{joiner}后用完", $"{name} runs out in ~{duration}");
            WarningWindow = window;
        }
        else if (windows.Count == 0)
        {
            Kind = PaceKind.Unknown;
            Text = lang.Pick("暂无法预测", "Forecast unavailable");
        }
        else
        {
            Kind = PaceKind.Normal;
            Text = lang.Pick("节奏正常", "On track");
        }
    }
}
