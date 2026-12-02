namespace QuotaRings.Core;

/// <summary>Widgets divide the accounts between them: each account shows in at most one widget. An account
/// shows in none only when its widget was closed (it is then hidden until shown again).</summary>
public static class WidgetLayout
{
    /// <summary>Makes a set of widgets follow the rule. Explicit lists claim their accounts first, in widget
    /// order; a widget saved as "all accounts" takes whatever is left. Widgets left with nothing are dropped.
    /// Accounts no widget shows, and that aren't hidden (a newly added account), join the first widget.
    /// With no accounts at all, the widgets stay, empty, to invite adding one.</summary>
    public static (List<WidgetConfig> Widgets, List<string> Hidden) Normalize(
        IReadOnlyList<WidgetConfig> widgets, IReadOnlyList<string> accounts, IReadOnlyList<string> hidden)
    {
        if (accounts.Count == 0) return (widgets.Select(w => w with { Accounts = [] }).ToList(), []);
        var known = accounts.ToHashSet();
        var hiddenSet = hidden.Where(known.Contains).ToHashSet();
        var claimed = new HashSet<string>();
        List<string> Ordered(IEnumerable<string> ids)
        {
            var set = ids.ToHashSet();
            return accounts.Where(set.Contains).ToList();
        }

        var explicitLists = new Dictionary<Guid, List<string>>();
        foreach (var widget in widgets.Where(w => w.Accounts.Count > 0))
            explicitLists[widget.Id] = widget.Accounts.Where(a => known.Contains(a) && !hiddenSet.Contains(a) && claimed.Add(a)).ToList();

        var result = new List<WidgetConfig>();
        foreach (var widget in widgets)
        {
            var mine = widget.Accounts.Count > 0
                ? explicitLists[widget.Id]
                : accounts.Where(a => !hiddenSet.Contains(a) && claimed.Add(a)).ToList();
            if (mine.Count > 0) result.Add(widget with { Accounts = Ordered(mine) });
        }

        var unshown = accounts.Where(a => !hiddenSet.Contains(a) && !claimed.Contains(a)).ToList();
        if (unshown.Count > 0)
        {
            if (result.Count > 0) result[0] = result[0] with { Accounts = Ordered(result[0].Accounts.Concat(unshown)) };
            else result.Add(new WidgetConfig { Accounts = unshown });
        }
        return (result, Ordered(hiddenSet));
    }

    /// <summary>Every way to group the accounts into widgets: all together first, each on its own last.
    /// Beyond four accounts there are too many to list, so only those two.</summary>
    public static List<List<List<string>>> Partitions(IReadOnlyList<string> accounts)
    {
        if (accounts.Count == 0) return [];
        if (accounts.Count > 4)
            return [[accounts.ToList()], accounts.Select(a => new List<string> { a }).ToList()];
        var all = new List<List<List<string>>>();
        void Place(int index, List<List<string>> groups)
        {
            if (index == accounts.Count)
            {
                all.Add(groups.Select(g => g.ToList()).ToList());
                return;
            }
            // By index: deeper calls add and remove groups while this level walks them.
            var existing = groups.Count;
            for (var g = 0; g < existing; g++)
            {
                groups[g].Add(accounts[index]);
                Place(index + 1, groups);
                groups[g].RemoveAt(groups[g].Count - 1);
            }
            groups.Add([accounts[index]]);
            Place(index + 1, groups);
            groups.RemoveAt(groups.Count - 1);
        }
        Place(0, []);
        return all.OrderBy(p => p.Count).ToList();
    }

    /// <summary>Whether two groupings are the same, whatever the order of the groups.</summary>
    public static bool SameGrouping(IEnumerable<IEnumerable<string>> a, IEnumerable<IEnumerable<string>> b)
    {
        static HashSet<string> Keys(IEnumerable<IEnumerable<string>> groups) =>
            groups.Select(g => string.Join("|", g.OrderBy(x => x, StringComparer.Ordinal))).ToHashSet();
        var left = Keys(a);
        var right = Keys(b);
        return left.SetEquals(right);
    }
}
