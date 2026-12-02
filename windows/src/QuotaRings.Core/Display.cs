namespace QuotaRings.Core;

public enum AccountDisplayState { Current, NeedsLogin, Error, Stale, NoData }

public static class Display
{
    public static string Text(this AccountDisplayState state, AppLanguage lang, bool cached = false, bool compact = false)
    {
        if (compact)
            return state switch
            {
                AccountDisplayState.Current => lang.Pick("已更新", "Updated"),
                AccountDisplayState.NeedsLogin => lang.Pick("需登录", "Log in"),
                AccountDisplayState.Error => lang.Pick("失败", "Failed"),
                AccountDisplayState.Stale => lang.Pick("已过期", "Stale"),
                _ => lang.Pick("暂无数据", "No data"),
            };
        return state switch
        {
            AccountDisplayState.Current => lang.Pick("已更新", "Updated"),
            AccountDisplayState.NeedsLogin => lang.Pick("需要重新登录", "Log in again"),
            AccountDisplayState.Error => cached ? lang.Pick("刷新失败 · 缓存数据", "Refresh failed · cached")
                                                : lang.Pick("刷新失败", "Refresh failed"),
            AccountDisplayState.Stale => lang.Pick("数据已过期", "Data out of date"),
            _ => lang.Pick("暂无额度数据", "No usage data"),
        };
    }

    /// <summary>Draw whichever windows exist, shortest first. A missing primary is not a 0% window.</summary>
    public static IReadOnlyList<UsageWindow> DisplayWindows(this AccountSnapshot account)
    {
        var windows = new[] { account.Primary, account.Secondary }.OfType<UsageWindow>().OrderBy(w => w.Seconds).ToList();
        if (windows.Count > 0) return windows;
        if (account.Models.Count > 0) return [account.Models.MaxBy(m => m.Percent)!];
        if (account.Extra is { } extra) return [new UsageWindow("extra_usage", extra.Percent, null, 30 * 86400)];
        return [];
    }

    public static UsageWindow? DisplayPrimary(this AccountSnapshot a) => a.DisplayWindows().FirstOrDefault();
    public static UsageWindow? DisplaySecondary(this AccountSnapshot a) => a.DisplayWindows().Skip(1).FirstOrDefault();
    public static bool HasUsageData(this AccountSnapshot a) => a.HasData || a.Models.Count > 0 || a.Extra is not null;
    public static bool HasDetails(this AccountSnapshot a) => a.Models.Count > 0 || a.Extra is not null;
    public static bool ShowsNumbers(this AccountSnapshot a) => a.DisplayWindows().Count > 0 && a.Status != AccountStatus.NeedsLogin;

    public static AccountDisplayState DisplayState(this AccountSnapshot a, DateTimeOffset now)
    {
        if (a.Status == AccountStatus.NeedsLogin) return AccountDisplayState.NeedsLogin;
        if (a.Status == AccountStatus.Error) return AccountDisplayState.Error;
        if (!a.HasUsageData()) return AccountDisplayState.NoData;
        if (a.IsStale(now)) return AccountDisplayState.Stale;
        return AccountDisplayState.Current;
    }

    /// <summary>The oldest successful update among the shown accounts, and the worst state.</summary>
    public static (DateTimeOffset? OldestSuccess, AccountDisplayState State) Freshness(
        IReadOnlyList<AccountSnapshot> accounts, DateTimeOffset now)
    {
        var oldest = accounts.Where(a => a.HasUsageData()).Select(a => a.UpdatedAt).OfType<DateTimeOffset>()
            .Cast<DateTimeOffset?>().DefaultIfEmpty(null).Min();
        var states = accounts.Select(a => a.DisplayState(now)).ToHashSet();
        // A successful account must not make a failed or uninitialized account look current.
        var order = new[] { AccountDisplayState.Error, AccountDisplayState.NeedsLogin, AccountDisplayState.NoData, AccountDisplayState.Stale };
        var state = order.FirstOrDefault(states.Contains, AccountDisplayState.Current);
        return (oldest, state);
    }

    public static IReadOnlyList<AccountSnapshot> Select(IReadOnlyList<AccountSnapshot> accounts, IReadOnlyCollection<string> chosen) =>
        chosen.Count == 0 ? accounts : accounts.Where(a => chosen.Contains(a.Id)).ToList();

    /// <summary>Splits items into evenly filled pages, e.g. 7 on a 6-account size becomes 4 + 3.</summary>
    public static List<List<T>> Pages<T>(IReadOnlyList<T> items, int capacity)
    {
        if (items.Count <= capacity || capacity <= 0) return [items.ToList()];
        var pageCount = (items.Count + capacity - 1) / capacity;
        var perPage = (items.Count + pageCount - 1) / pageCount;
        var pages = new List<List<T>>();
        for (var i = 0; i < items.Count; i += perPage) pages.Add(items.Skip(i).Take(perPage).ToList());
        return pages;
    }

    /// <summary>The ring legend name: the window length for generic windows, else the model name.</summary>
    public static string WindowLabel(this UsageWindow window, AppLanguage lang)
    {
        if (window.Label == "extra_usage") return lang.Pick("超额", "Extra");
        string[] generic = ["", "five_hour", "seven_day", "primary_window", "secondary_window"];
        return generic.Contains(window.Label) ? Format.WindowName(window.Seconds, lang) : window.Label;
    }
}
