using System.Globalization;

namespace QuotaRings.Core;

public static class Format
{
    private static long? Integer(double value) =>
        double.IsFinite(value) && Math.Abs(value) < 9e15 ? (long)Math.Truncate(value) : null;

    public static string Percent(double value)
    {
        if (!(value >= 0) || Integer(Math.Round(value, MidpointRounding.AwayFromZero)) is not { } percent) return "—";
        return $"{percent}%";
    }

    /// <summary>"5 小时" / "5h", "本周" / "Week", "本月" / "Month", or the length in hours or days.</summary>
    public static string WindowName(double seconds, AppLanguage lang)
    {
        if (!(seconds > 0) || Integer(Math.Round(seconds / 3600, MidpointRounding.AwayFromZero)) is not { } hours || hours <= 0)
            return lang.Pick("未知", "Unknown");
        return hours switch
        {
            24 => lang.Pick("今日", "Today"),
            168 => lang.Pick("本周", "Week"),
            >= 672 and <= 744 => lang.Pick("本月", "Month"),
            < 48 => lang.Pick($"{hours} 小时", $"{hours}h"),
            _ => lang.Pick($"{hours / 24} 天", $"{hours / 24}d"),
        };
    }

    /// <summary>"5 小时 37% · 本周 62%" / "5h 37% · Week 62%"</summary>
    public static string Summary(AccountSnapshot account, AppLanguage lang) =>
        string.Join(" · ", new[] { account.Primary, account.Secondary }.OfType<UsageWindow>()
            .Select(w => $"{WindowName(w.Seconds, lang)} {Percent(w.Percent)}"));

    /// <summary>"2小时13分钟" / "2h 13m", hours and minutes only.</summary>
    public static string HoursMinutes(long seconds, AppLanguage lang)
    {
        long hours = seconds / 3600, minutes = seconds % 3600 / 60;
        if (lang.IsEnglish())
            return hours > 0 ? (minutes > 0 ? $"{hours}h {minutes}m" : $"{hours}h") : $"{minutes}m";
        return hours > 0 ? (minutes > 0 ? $"{hours}小时{minutes}分钟" : $"{hours}小时") : $"{minutes}分钟";
    }

    /// <summary>"2:13:05" or "13:05", the ticking timer used when seconds are shown.</summary>
    public static string Timer(long seconds)
    {
        long hours = seconds / 3600, minutes = seconds % 3600 / 60, rest = seconds % 60;
        return hours > 0 ? $"{hours}:{minutes:00}:{rest:00}" : $"{minutes}:{rest:00}";
    }

    private static string Remaining(long seconds, AppLanguage lang, bool showSeconds) =>
        showSeconds ? Timer(seconds) : HoursMinutes(seconds, lang);

    /// <summary>"2小时13分钟后" / "in 2h 13m" within a day, "周四 09:00" / "Thu 09:00" further out.</summary>
    public static string Countdown(DateTimeOffset? date, DateTimeOffset now, AppLanguage lang, bool showSeconds = false)
    {
        if (date is not { } at) return lang.Pick("未开始", "Not started");
        if (Integer((at - now).TotalSeconds) is not { } seconds) return lang.Pick("未知", "Unknown");
        if (seconds <= 0) return lang.Pick("即将重置", "Resetting");
        if (seconds >= 86400) return WeekdayTime(at, lang);
        var duration = Remaining(seconds, lang, showSeconds);
        return lang.Pick($"{duration}后", $"in {duration}");
    }

    /// <summary>"3小时33分钟后重置" / "Resets in 3h 33m", "周六 00:00 重置" / "Resets Sat 00:00"</summary>
    public static string ResetPhrase(DateTimeOffset? date, DateTimeOffset now, AppLanguage lang, bool showSeconds = false)
    {
        if (date is not { } at) return lang.Pick("窗口未开始", "Window not started");
        if (Integer((at - now).TotalSeconds) is not { } seconds) return lang.Pick("重置时间未知", "Reset time unknown");
        if (seconds <= 0) return lang.Pick("即将重置", "Resetting now");
        if (seconds >= 86400)
        {
            var when = WeekdayTime(at, lang);
            return lang.Pick($"{when} 重置", $"Resets {when}");
        }
        var duration = Remaining(seconds, lang, showSeconds);
        return lang.Pick($"{duration}后重置", $"Resets in {duration}");
    }

    /// <summary>"45 分钟" / "45 min", "1:20", "1 天 6 小时" / "1d 6h", "4 天" / "4 days"</summary>
    public static string Duration(double interval, AppLanguage lang)
    {
        if (!(interval >= 0) || Integer(interval) is not { } seconds) return lang.Pick("未知", "Unknown");
        if (seconds < 3600)
        {
            var minutes = Math.Max(1, seconds / 60);
            return lang.Pick($"{minutes} 分钟", $"{minutes} min");
        }
        if (seconds < 86400) return $"{seconds / 3600}:{seconds % 3600 / 60:00}";
        long days = seconds / 86400, hours = seconds % 86400 / 3600;
        if (days < 3 && hours > 0) return lang.Pick($"{days} 天 {hours} 小时", $"{days}d {hours}h");
        return lang.Pick($"{days} 天", days == 1 ? "1 day" : $"{days} days");
    }

    private static readonly string[] ZhWeekdays = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"];
    private static readonly string[] EnWeekdays = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    /// <summary>Overridable for tests; the local time zone otherwise.</summary>
    public static TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Local;

    /// <summary>"周四 09:00" / "Thu 09:00"</summary>
    public static string WeekdayTime(DateTimeOffset date, AppLanguage lang)
    {
        var local = TimeZoneInfo.ConvertTime(date, TimeZone);
        var day = (lang.IsEnglish() ? EnWeekdays : ZhWeekdays)[(int)local.DayOfWeek];
        return $"{day} {local.ToString("HH:mm", CultureInfo.InvariantCulture)}";
    }

    /// <summary>"3 分钟前更新" / "Updated 3 min ago", or with <paramref name="short"/> "3 分钟前" / "3 min ago".</summary>
    public static string Updated(DateTimeOffset? date, DateTimeOffset now, AppLanguage lang, bool @short = false,
                                 bool showSeconds = false)
    {
        if (date is not { } at) return lang.Pick("尚未更新", "Not updated yet");
        if (Integer((now - at).TotalSeconds) is not { } seconds) return lang.Pick("更新时间未知", "Update time unknown");
        seconds = Math.Max(0, seconds);
        long minutes = seconds / 60;
        string ago;
        if (seconds < 1)
            return @short ? lang.Pick("刚刚", "Just now") : lang.Pick("刚刚更新", "Updated just now");
        if (showSeconds && minutes < 60)
            ago = minutes == 0 ? lang.Pick($"{seconds} 秒前", $"{seconds}s ago")
                               : lang.Pick($"{minutes} 分 {seconds % 60} 秒前", $"{minutes}m {seconds % 60}s ago");
        else if (minutes < 1)
            return @short ? lang.Pick("刚刚", "Just now") : lang.Pick("刚刚更新", "Updated just now");
        else
            ago = minutes < 60 ? lang.Pick($"{minutes} 分钟前", $"{minutes} min ago")
                               : lang.Pick($"{minutes / 60} 小时前", $"{minutes / 60} h ago");
        return @short ? ago : lang.Pick($"{ago}更新", $"Updated {ago}");
    }

    public static string Money(double value, string currency)
    {
        if (!(value >= 0) || Integer(value) is null) return "—";
        var symbols = new Dictionary<string, string> { ["USD"] = "$", ["GBP"] = "£", ["EUR"] = "€", ["CNY"] = "¥", ["JPY"] = "¥" };
        var symbol = symbols.TryGetValue(currency.ToUpperInvariant(), out var s) ? s : currency + " ";
        return symbol + value.ToString(value >= 100 ? "F0" : "F2", CultureInfo.InvariantCulture);
    }
}
