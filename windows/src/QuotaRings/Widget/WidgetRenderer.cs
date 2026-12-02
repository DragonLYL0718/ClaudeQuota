using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using QuotaRings.Core;
using QuotaRings.UI;

namespace QuotaRings.Widget;

/// <summary>Everything one render needs.</summary>
public sealed record RenderContext(Palette P, DateTimeOffset Now, bool ShowSeconds, bool IsRefreshing)
{
    /// <summary>Account id → its ring colour on the floating ball; a dot before the name shows it.</summary>
    public IReadOnlyDictionary<string, Color>? AccountColors { get; init; }

    public AppLanguage Lang => P.Lang;
}

/// <summary>Builds the widget's content: the header with the refresh button, then the layout for the
/// widget size and the number of accounts on the page.</summary>
public sealed class WidgetRenderer(RenderContext c)
{
    private Palette P => c.P;

    public static Size SizeOf(WidgetSize size) => size switch
    {
        WidgetSize.Small => new Size(170, 170),
        WidgetSize.Medium => new Size(364, 170),
        _ => new Size(364, 382),
    };

    public static int Capacity(WidgetSize size) => size == WidgetSize.Large ? 6 : 4;

    /// <summary>Tag of elements that handle their own clicks, so the widget doesn't page or drag.</summary>
    public const string ButtonTag = "button";

    public FrameworkElement Build(WidgetSize size, IReadOnlyList<AccountSnapshot> accounts, int page, int pageCount,
                                  IReadOnlyList<double> pageLevels, Action refresh)
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = Header(size, accounts, refresh);
        root.Children.Add(header);
        var body = Layout(size, accounts);
        body.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        if (pageCount > 1)
        {
            var dots = PageDots(pageLevels, page);
            dots.Margin = new Thickness(0, 6, 0, 0);
            Grid.SetRow(dots, 2);
            root.Children.Add(dots);
        }
        return root;
    }

    public FrameworkElement Empty(bool selectionMissing)
    {
        var stack = VStack(6,
            Icon(Glyph.Gauge, 22, P.Secondary),
            Wrap(selectionMissing
                ? c.Lang.Pick("所选账号已移除，请右键小组件重新选择账号", "Selected accounts were removed. Right-click this widget to choose accounts.")
                : c.Lang.Pick("右键托盘图标 → 设置，添加账号", "Open Settings from the tray icon to add an account"), 11, P.Secondary));
        stack.HorizontalAlignment = HorizontalAlignment.Center;
        stack.VerticalAlignment = VerticalAlignment.Center;
        return stack;
    }

    private FrameworkElement Layout(WidgetSize size, IReadOnlyList<AccountSnapshot> accounts) => (size, accounts.Count) switch
    {
        (WidgetSize.Small, 1) => SmallHero(accounts[0]),
        (WidgetSize.Small, 2) => Columns(accounts.Select(a => CompactCell(a, 64)), 10),
        (WidgetSize.Small, _) => SmallGrid(accounts),
        (WidgetSize.Large, 1) => LargeHero(accounts[0]),
        (WidgetSize.Large, 2) => Columns(accounts.Select(a => LargeColumn(a, LargeDetailRows(accounts))), 12, divider: true),
        (WidgetSize.Large, _) => LargeList(accounts),
        (_, 1) => MediumHero(accounts[0]),
        (_, 2) => Columns(accounts.Select(MediumAccount), 10, divider: true),
        _ => Columns(accounts.Select(a => CompactCell(a, accounts.Count == 3 ? 64 : 56)), 6),
    };

    // Primitives

    private static TextBlock T(string text, double size, Brush brush, FontWeight? weight = null,
                               TextAlignment align = TextAlignment.Left)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = size, Foreground = brush, FontWeight = weight ?? FontWeights.Normal,
            FontFamily = Theme.Font, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
            TextAlignment = align,
        };
        Typography.SetNumeralAlignment(block, FontNumeralAlignment.Tabular);
        return block;
    }

    /// <summary>The account's name, framed in a rounded box of its ball colour when the ball is in use.</summary>
    private FrameworkElement NameText(AccountSnapshot account, double size, Brush brush, FontWeight? weight = null,
                                      TextAlignment align = TextAlignment.Left)
    {
        var block = T(account.Name, size, brush, weight, align);
        block.ToolTip = account.Name;
        if (c.AccountColors?.TryGetValue(account.Id, out var color) != true) return block;
        // Pulled in a pixel top and bottom so the box fits the rows sized for plain text.
        block.Margin = new Thickness(0, -1, 0, -1);
        return new Border
        {
            Child = block, BorderBrush = new SolidColorBrush(color), BorderThickness = new Thickness(1.3),
            Background = new SolidColorBrush(Color.FromArgb(0x24, color.R, color.G, color.B)),
            CornerRadius = new CornerRadius(size * 0.5), Padding = new Thickness(size * 0.45, 0, size * 0.45, 0),
            HorizontalAlignment = align == TextAlignment.Center ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static TextBlock Wrap(string text, double size, Brush brush)
    {
        var block = T(text, size, brush, align: TextAlignment.Center);
        block.TextWrapping = TextWrapping.Wrap;
        block.TextTrimming = TextTrimming.None;
        return block;
    }

    private static TextBlock Icon(string glyph, double size, Brush brush) => new()
    {
        Text = glyph, FontFamily = Theme.Icons, FontSize = size, Foreground = brush,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static Stack HStack(double spacing, params UIElement?[] children) => Fill(new Stack { Orientation = Orientation.Horizontal, Spacing = spacing }, children);
    private static Stack VStack(double spacing, params UIElement?[] children) => Fill(new Stack { Spacing = spacing }, children);

    private static Stack Fill(Stack stack, UIElement?[] children)
    {
        foreach (var child in children.OfType<UIElement>()) stack.Children.Add(child);
        return stack;
    }

    /// <summary>Scales the content down as a whole when it doesn't fit.</summary>
    private static Viewbox Fit(UIElement child, HorizontalAlignment align = HorizontalAlignment.Center) => new()
    {
        Child = child, StretchDirection = StretchDirection.DownOnly, Stretch = Stretch.Uniform, HorizontalAlignment = align,
    };

    private static T With<T>(T element, Action<T> configure) where T : FrameworkElement
    {
        configure(element);
        return element;
    }

    private static Grid Columns(IEnumerable<FrameworkElement> items, double spacing, bool divider = false, Brush? dividerBrush = null)
    {
        var grid = new Grid();
        var index = 0;
        foreach (var item in items)
        {
            if (index > 0)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(spacing) });
                if (divider)
                {
                    var line = new Border { Width = 1, Background = dividerBrush ?? Theme.Brush(0x808080, 0.25), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 6) };
                    Grid.SetColumn(line, grid.ColumnDefinitions.Count - 1);
                    grid.Children.Add(line);
                }
            }
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(item, grid.ColumnDefinitions.Count - 1);
            grid.Children.Add(item);
            index++;
        }
        return grid;
    }

    private static Grid Rows(params (GridLength Height, UIElement? Child)[] rows)
    {
        var grid = new Grid();
        foreach (var (height, child) in rows)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = height });
            if (child is null) continue;
            Grid.SetRow(child, grid.RowDefinitions.Count - 1);
            grid.Children.Add(child);
        }
        return grid;
    }

    private static GridLength Auto => GridLength.Auto;
    private static GridLength Star => new(1, GridUnitType.Star);
    private static GridLength Px(double value) => new(value);

    // Labels

    private Run R(string text, Brush? brush = null, FontWeight? weight = null)
    {
        var run = new Run(text);
        if (brush is not null) run.Foreground = brush;
        if (weight is { } w) run.FontWeight = w;
        return run;
    }

    /// <summary>"本周 62%" / "Week 62%" with the number coloured by level.</summary>
    private TextBlock LabelledPercent(string label, double percent, double size = 11)
    {
        var block = T("", size, P.Secondary);
        block.Inlines.Add(R(label + " "));
        block.Inlines.Add(R(Format.Percent(percent), P.Text(percent), P.Weight(percent)));
        return block;
    }

    private UIElement? CriticalMark(double percent, double size = 10) =>
        percent >= 90 ? Icon(Glyph.Critical, size, P.Text(percent)) : null;

    private FrameworkElement Pill(string text) => new Border
    {
        Background = P.Subtle, CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 0, 6, 1),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        Child = T(text, 11, P.Secondary, FontWeights.Medium),
    };

    /// <summary>"Claude Max", or just "Max" where the account is named after the service.</summary>
    private FrameworkElement? ProductPill(AccountSnapshot account)
    {
        if (account.Name != account.Service.DisplayName()) return Pill(account.Product);
        return account.Plan is { } plan ? Pill(plan) : null;
    }

    /// <summary>The name, followed by the plan where it fits.</summary>
    private FrameworkElement Title(AccountSnapshot account, double size)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Star });
        var name = NameText(account, size, P.Primary, FontWeights.SemiBold);
        name.ToolTip = account.Name;
        grid.Children.Add(name);
        if (ProductPill(account) is { } pill)
        {
            pill.Margin = new Thickness(6, 0, 0, 0);
            pill.ClipToBounds = true;
            Grid.SetColumn(pill, 1);
            grid.Children.Add(pill);
        }
        return grid;
    }

    private FrameworkElement WindowLegend(UsageWindow window, bool inner, double size = 11) => HStack(5,
        new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = inner ? P.FillFaded(window.Percent) : P.Fill(window.Percent), VerticalAlignment = VerticalAlignment.Center },
        LabelledPercent(P.Name(window), window.Percent, size),
        CriticalMark(window.Percent));

    private string ResetText(DateTimeOffset? date, bool phrase = false, string prefix = "") =>
        prefix + (phrase ? Format.ResetPhrase(date, c.Now, c.Lang, c.ShowSeconds) : Format.Countdown(date, c.Now, c.Lang, c.ShowSeconds));

    /// <summary>Spending has an amount and budget, not a reset timer.</summary>
    private TextBlock WindowDetail(AccountSnapshot account, UsageWindow window, double size = 11, bool phrase = false)
    {
        if (window.Label == "extra_usage" && account.Extra is { } extra)
            return T($"{Format.Money(extra.Used, extra.Currency)} / {Format.Money(extra.Limit, extra.Currency)}", size, P.Secondary);
        return T(ResetText(window.ResetsAt, phrase), size, P.Secondary);
    }

    private FrameworkElement StatusLabel(AccountSnapshot account, bool compact = false, double size = 11)
    {
        var state = account.DisplayState(c.Now);
        var label = HStack(4, Icon(Glyph.For(state), size - 1, P.Secondary),
            T(state.Text(c.Lang, account.HasData, compact), size, P.Secondary));
        label.ToolTip = account.Message ?? state.Text(c.Lang, account.HasData);
        return label;
    }

    private FrameworkElement PaceLabel(PaceStatus status)
    {
        var warning = status.Kind is PaceKind.Fast or PaceKind.Exhausted;
        var brush = warning ? P.Text(status.Kind == PaceKind.Exhausted ? 100 : 75) : P.Secondary;
        return new Border
        {
            Background = P.Subtle, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = HStack(4, Icon(Glyph.For(status.Kind), 10, brush),
                T(status.Text, 11, brush, warning ? FontWeights.SemiBold : FontWeights.Normal)),
        };
    }

    private FrameworkElement StatusOrPace(AccountSnapshot account) =>
        account.DisplayState(c.Now) != AccountDisplayState.Current
            ? With(StatusLabel(account), e => e.HorizontalAlignment = HorizontalAlignment.Center)
            : PaceLabel(new PaceStatus(account, c.Now, c.Lang));

    private FrameworkElement MiniBar(string label, double percent, string value)
    {
        var grid = new Grid { Height = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Px(50) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Star });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 38 });
        var name = T(label, 11, P.Secondary);
        name.ToolTip = label;
        grid.Children.Add(name);
        var track = new Grid { Height = 4, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        track.Children.Add(new Border { Background = P.Track, CornerRadius = new CornerRadius(2) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(percent / 100, 0.02, 1), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - Math.Clamp(percent / 100, 0.02, 1), GridUnitType.Star) });
        var bar = new Border { Background = P.Fill(percent), CornerRadius = new CornerRadius(2) };
        Grid.SetColumnSpan(track.Children[0], 2);
        track.Children.Add(bar);
        Grid.SetColumn(track, 1);
        grid.Children.Add(track);
        var number = T(value, 11, P.Text(percent), P.Weight(percent), TextAlignment.Right);
        Grid.SetColumn(number, 2);
        grid.Children.Add(number);
        return grid;
    }

    /// <summary>Per-model limits and extra usage, with an overflow summary past <paramref name="rowLimit"/>.</summary>
    private FrameworkElement DetailBars(AccountSnapshot account, int rowLimit)
    {
        var overflow = account.Models.Count + (account.Extra is null ? 0 : 1) > rowLimit;
        var models = overflow
            ? account.Models.OrderByDescending(m => m.Percent).ThenBy(m => m.Label, StringComparer.Ordinal).ToList()
            : account.Models.ToList();
        var rows = models.Select(m => (Label: m.Label, Percent: m.Percent, Value: Format.Percent(m.Percent))).ToList();
        if (account.Extra is { } extra)
            rows.Add((c.Lang.Pick("超额", "Extra"), extra.Percent, Format.Money(extra.Used, extra.Currency)));
        var visibleCount = overflow ? Math.Max(0, rowLimit - 1) : rows.Count;
        // Extra spending remains visible even when model limits need a summary.
        var visible = overflow && account.Extra is not null && visibleCount > 0
            ? rows.Take(visibleCount - 1).Append(rows[^1]).ToList()
            : rows.Take(visibleCount).ToList();
        var stack = VStack(4, visible.Select(r => (UIElement)MiniBar(r.Label, r.Percent, r.Value)).ToArray());
        if (overflow)
        {
            var more = T(c.Lang.Pick($"另有 {rows.Count - visible.Count} 项限额", $"+{rows.Count - visible.Count} more limits"), 10, P.Secondary);
            more.ToolTip = string.Join("\n", rows.Select(r => $"{r.Label}: {r.Value}"));
            stack.Children.Add(more);
        }
        return stack;
    }

    // Rings

    /// <summary>An account's rings with the shorter window's percentage, and optionally its name, in the middle.</summary>
    private FrameworkElement Ring(AccountSnapshot account, double size, double lineWidth, double fontSize,
                                  bool showsPercent = true, bool showsName = false)
    {
        var grid = new Grid { Width = size, Height = size };
        var primary = account.DisplayPrimary();
        var percent = primary?.Percent ?? 0;
        var shows = account.ShowsNumbers();
        grid.Children.Add(new DualRing
        {
            Outer = shows ? percent : 0, Inner = shows ? account.DisplaySecondary()?.Percent : null,
            LineWidth = lineWidth, Palette = P,
        });
        if (shows && showsPercent)
        {
            var number = T(Format.Percent(percent), percent >= 100 ? fontSize * 0.8 : fontSize, P.Text(percent), P.Weight(percent), TextAlignment.Center);
            number.FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
            var center = VStack(0, number, showsName && primary is not null ? T(P.Name(primary), 11, P.Secondary, align: TextAlignment.Center) : null);
            var fit = Fit(center);
            // Keep the label inside the inner ring, when there is one.
            fit.Margin = new Thickness(lineWidth * 2 + (account.DisplaySecondary() is null ? 0 : lineWidth / 2 + 1));
            fit.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(fit);
        }
        else if (!shows)
        {
            var icon = Icon(Glyph.For(account.DisplayState(c.Now)), fontSize, P.Secondary);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            grid.Children.Add(icon);
        }
        var state = account.DisplayState(c.Now);
        var peak = account.DisplayWindows().Select(w => w.Percent).DefaultIfEmpty(0).Max();
        string? badge = null;
        Brush? badgeBrush = null;
        if (state != AccountDisplayState.Current && shows) (badge, badgeBrush) = (Glyph.For(state), P.Text(75));
        else if (state == AccountDisplayState.Current && peak >= 90) (badge, badgeBrush) = (Glyph.Critical, P.Text(peak));
        if (badge is not null)
        {
            grid.Children.Add(new Border
            {
                Background = P.Background, CornerRadius = new CornerRadius(20), Padding = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Child = Icon(badge, Math.Max(9, Math.Min(12, fontSize / 2)), badgeBrush!),
                ToolTip = state.Text(c.Lang, account.HasData),
            });
        }
        grid.ToolTip = account.Name + ": " + string.Join(", ", account.DisplayWindows().Select(w => $"{P.Name(w)} {Format.Percent(w.Percent)}"))
                       + ". " + state.Text(c.Lang, account.HasData);
        return grid;
    }

    /// <summary>A ring drawn <paramref name="size"/> across, scaled down to fit the room left.</summary>
    private FrameworkElement FittingRing(AccountSnapshot account, double size, double lineWidth, double fontSize, bool showsName = false) =>
        Fit(Ring(account, size, lineWidth, fontSize, showsName: showsName));

    // Header and paging

    private FrameworkElement Header(WidgetSize size, IReadOnlyList<AccountSnapshot> accounts, Action refresh)
    {
        var small = size == WidgetSize.Small;
        var (oldest, state) = Display.Freshness(accounts, c.Now);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = small ? new GridLength(0) : GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Star });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (!small) grid.Children.Add(T(P.AppName, 12, P.Secondary, FontWeights.SemiBold));

        FrameworkElement status;
        if (state != AccountDisplayState.Current)
            status = HStack(3, Icon(Glyph.For(state), 10, P.Secondary), T(state.Text(c.Lang, compact: small), 11, P.Secondary));
        else
            status = T(oldest is null ? c.Lang.Pick("尚未更新", "Not updated yet")
                                      : Format.Updated(oldest, c.Now, c.Lang, @short: small, showSeconds: c.ShowSeconds), 11, P.Secondary);
        status.ToolTip = Format.Updated(oldest, c.Now, c.Lang);
        status.HorizontalAlignment = small ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        status.VerticalAlignment = VerticalAlignment.Center;
        status.Margin = new Thickness(small ? 0 : 6, 0, 6, 0);
        Grid.SetColumn(status, 1);
        grid.Children.Add(status);

        var button = RefreshButton(state != AccountDisplayState.Current, refresh);
        Grid.SetColumn(button, 2);
        grid.Children.Add(button);
        return grid;
    }

    private FrameworkElement RefreshButton(bool stale, Action refresh)
    {
        var refreshing = c.IsRefreshing;
        var accent = P.Fill(0);
        var brush = refreshing ? accent : P.Secondary;
        var content = HStack(3,
            Icon(refreshing ? Glyph.More : stale ? Glyph.Warning : Glyph.Refresh, 9, brush),
            T(refreshing ? c.Lang.Pick("刷新中", "Refreshing") : c.Lang.Pick("刷新", "Refresh"), 11, brush, FontWeights.Medium));
        var button = new Border
        {
            Height = 18, Padding = new Thickness(7, 0, 7, 0), CornerRadius = new CornerRadius(9),
            Background = refreshing ? Faded(accent, 0.18) : P.Subtle, Child = content, Tag = ButtonTag,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = c.Lang.Pick("立即刷新", "Refresh now"),
        };
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (!c.IsRefreshing) refresh();
        };
        return button;
    }

    private static Brush Faded(Brush brush, double opacity)
    {
        var color = ((SolidColorBrush)brush).Color;
        return Theme.Brush((uint)(color.R << 16 | color.G << 8 | color.B), opacity);
    }

    /// <summary>Page position. A dot for another page turns orange or red when an account there is high.</summary>
    private FrameworkElement PageDots(IReadOnlyList<double> levels, int current)
    {
        var stack = HStack(5, levels.Select((level, index) => (UIElement)new Border
        {
            Width = index == current ? 12 : 5, Height = 5, CornerRadius = new CornerRadius(2.5),
            Background = index == current ? P.Primary : level >= 70 ? P.Fill(level) : Theme.Brush(P.Dark ? 0xFFFFFFu : 0, 0.25),
        }).ToArray());
        stack.HorizontalAlignment = HorizontalAlignment.Center;
        stack.ToolTip = c.Lang.Pick($"第 {current + 1} 页，共 {levels.Count} 页 · 点击翻页", $"Page {current + 1} of {levels.Count} · click to turn");
        return stack;
    }

    // Shared cells

    /// <summary>Ring, name, the shorter window's reset and the longer window's percentage, stacked.</summary>
    private FrameworkElement CompactCell(AccountSnapshot account, double ringSize)
    {
        var name = NameText(account, 11, P.Primary, FontWeights.SemiBold, TextAlignment.Center);
        name.ToolTip = account.Name;
        FrameworkElement line1;
        if (account.DisplayState(c.Now) != AccountDisplayState.Current)
            line1 = With(StatusLabel(account, compact: true), e => e.HorizontalAlignment = HorizontalAlignment.Center);
        else if (!account.HasData && account.DisplayPrimary() is { } primary)
            line1 = T(P.Name(primary), 11, P.Secondary, align: TextAlignment.Center);
        else
            line1 = T(ResetText(account.DisplayPrimary()?.ResetsAt), 11, P.Secondary, align: TextAlignment.Center);
        UIElement? line2 = account.ShowsNumbers() && account.DisplaySecondary() is { } secondary
            ? With(LabelledPercent(P.Name(secondary), secondary.Percent), e => e.TextAlignment = TextAlignment.Center)
            : null;
        return Rows(
            (Star, FittingRing(account, ringSize, Math.Max(4, ringSize / 9), 13)),
            (Px(4), null),
            (Px(15), Fit(name)),
            (Px(15), Fit(line1)),
            (Px(15), line2 is null ? null : Fit(line2)));
    }

    // Small

    private FrameworkElement SmallHero(AccountSnapshot account)
    {
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = Star });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = NameText(account, 13, P.Primary, FontWeights.SemiBold);
        name.ToolTip = account.Name;
        top.Children.Add(name);
        if (ProductPill(account) is { } pill)
        {
            pill.Margin = new Thickness(4, 0, 0, 0);
            Grid.SetColumn(pill, 1);
            top.Children.Add(pill);
        }

        FrameworkElement footer;
        if (account.DisplayState(c.Now) != AccountDisplayState.Current)
            footer = With(StatusLabel(account), e => e.HorizontalAlignment = HorizontalAlignment.Center);
        else if (!account.HasData && account.Models.Count == 0 && account.Extra is { } extra)
            footer = T($"{Format.Money(extra.Used, extra.Currency)} / {Format.Money(extra.Limit, extra.Currency)}", 11, P.Secondary, align: TextAlignment.Center);
        else
        {
            var block = T(ResetText(account.DisplayPrimary()?.ResetsAt), 11, P.Secondary, align: TextAlignment.Center);
            if (account.DisplaySecondary() is { } secondary)
            {
                block.Inlines.Add(R(" · " + P.Name(secondary) + " "));
                block.Inlines.Add(R(Format.Percent(secondary.Percent), P.Text(secondary.Percent), P.Weight(secondary.Percent)));
            }
            footer = block;
        }
        return Rows((Auto, top), (Px(6), null), (Star, FittingRing(account, 82, 9, 20, showsName: true)), (Px(6), null), (Auto, Fit(footer)));
    }

    /// <summary>Three or four accounts in a 2×2 grid of rings.</summary>
    private FrameworkElement SmallGrid(IReadOnlyList<AccountSnapshot> accounts)
    {
        var grid = new UniformGrid { Columns = 2, Rows = (accounts.Count + 1) / 2 };
        foreach (var account in accounts)
        {
            var name = NameText(account, 10, P.Primary, FontWeights.SemiBold, TextAlignment.Center);
            name.ToolTip = account.Name;
            grid.Children.Add(Rows((Star, FittingRing(account, 42, 4, 11)), (Px(2), null), (Px(13), name)));
        }
        return grid;
    }

    // Medium

    private FrameworkElement MediumHero(AccountSnapshot account)
    {
        var details = VStack(5, Title(account, 14));
        if (account.Status == AccountStatus.NeedsLogin)
            details.Children.Add(Wrap(c.Lang.Pick("请在托盘图标 → 设置里重新登录", "Log in again from the tray icon → Settings"), 11, P.Secondary));
        else
        {
            var windows = account.DisplayWindows();
            for (var i = 0; i < windows.Count; i++)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = Star });
                row.Children.Add(WindowLegend(windows[i], i > 0));
                var detail = WindowDetail(account, windows[i], phrase: true);
                detail.Margin = new Thickness(8, 0, 0, 0);
                Grid.SetColumn(detail, 1);
                row.Children.Add(detail);
                details.Children.Add(row);
            }
            var status = StatusOrPace(account);
            status.HorizontalAlignment = HorizontalAlignment.Left;
            status.Margin = new Thickness(0, 2, 0, 0);
            details.Children.Add(status);
        }
        details.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Star });
        var ring = FittingRing(account, 100, 10, 22, showsName: true);
        ring.Margin = new Thickness(0, 0, 14, 0);
        grid.Children.Add(ring);
        Grid.SetColumn(details, 1);
        grid.Children.Add(details);
        return grid;
    }

    private FrameworkElement MediumAccount(AccountSnapshot account)
    {
        UIElement? primaryLegend = account.DisplayState(c.Now) != AccountDisplayState.Current
            ? StatusLabel(account, compact: true)
            : account.DisplayPrimary() is { } primary ? T(P.Name(primary), 11, P.Secondary) : null;
        UIElement? secondaryLegend = account.ShowsNumbers() && account.DisplaySecondary() is { } secondary
            ? LabelledPercent(P.Name(secondary), secondary.Percent) : null;
        UIElement? Reset(UsageWindow? window) => window is null ? null : WindowDetail(account, window);
        var name = NameText(account, 13, P.Primary, FontWeights.SemiBold);
        name.ToolTip = account.Name;
        var details = Rows(
            (Px(17), name),
            (Px(18), ProductPill(account)),
            (Px(3), null),
            (Px(15), primaryLegend),
            (Px(15), Reset(account.ShowsNumbers() ? account.DisplayPrimary() : null)),
            (Px(15), secondaryLegend),
            (Px(15), Reset(account.ShowsNumbers() ? account.DisplaySecondary() : null)));
        details.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Star });
        var ring = Ring(account, 58, 6, 13);
        ring.Margin = new Thickness(0, 0, 8, 0);
        grid.Children.Add(ring);
        Grid.SetColumn(details, 1);
        grid.Children.Add(details);
        return grid;
    }

    // Large

    private FrameworkElement LargeHero(AccountSnapshot account)
    {
        var info = VStack(8, VStack(3, With(NameText(account, 15, P.Primary, FontWeights.SemiBold), e => e.ToolTip = account.Name), ProductPill(account)));
        if (account.Status == AccountStatus.NeedsLogin)
            info.Children.Add(Wrap(c.Lang.Pick("请在托盘图标 → 设置里重新登录", "Log in again from the tray icon → Settings"), 11, P.Secondary));
        else
        {
            var windows = account.DisplayWindows();
            for (var i = 0; i < windows.Count; i++)
                info.Children.Add(VStack(1, WindowLegend(windows[i], i > 0, 12),
                    With(WindowDetail(account, windows[i], phrase: true), e => e.Margin = new Thickness(12, 0, 0, 0))));
        }
        info.VerticalAlignment = VerticalAlignment.Center;
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = Star });
        var ring = Ring(account, 126, 13, 28, showsName: true);
        ring.Margin = new Thickness(0, 0, 18, 0);
        top.Children.Add(ring);
        Grid.SetColumn(info, 1);
        top.Children.Add(info);

        var content = VStack(10, top);
        if (account.HasDetails() && account.Status != AccountStatus.NeedsLogin)
        {
            content.Children.Add(new Border { Height = 1, Background = P.Divider });
            content.Children.Add(DetailBars(account, 5));
        }
        content.VerticalAlignment = VerticalAlignment.Center;
        return Rows((Star, content), (Auto, account.Status == AccountStatus.NeedsLogin ? null : StatusOrPace(account)));
    }

    private static int LargeDetailRows(IReadOnlyList<AccountSnapshot> accounts) => Math.Min(5,
        accounts.Where(a => a.Status != AccountStatus.NeedsLogin)
            .Select(a => a.Models.Count + (a.Extra is null ? 0 : 1)).DefaultIfEmpty(0).Max());

    /// <summary>One of two centred columns. Both reserve the same detail area.</summary>
    private FrameworkElement LargeColumn(AccountSnapshot account, int detailRows)
    {
        double ringSize = detailRows switch { 0 => 118, <= 3 => 96, 4 => 82, _ => 64 };
        var name = NameText(account, 13, P.Primary, FontWeights.SemiBold, TextAlignment.Center);
        name.ToolTip = account.Name;
        var pill = ProductPill(account);
        if (pill is not null) pill.HorizontalAlignment = HorizontalAlignment.Center;

        // The shorter window's reset time sits right under the ring it belongs to.
        UIElement? primaryReset = account.ShowsNumbers() && account.DisplayPrimary() is { } primary
            ? With(WindowDetail(account, primary, 12, phrase: true), e => e.TextAlignment = TextAlignment.Center) : null;
        UIElement? secondary = null;
        if (account.Status == AccountStatus.NeedsLogin)
            secondary = Wrap(c.Lang.Pick("请在设置里重新登录", "Open Settings to log in again"), 11, P.Secondary);
        else if (account.DisplaySecondary() is { } window)
            secondary = VStack(2, With(WindowLegend(window, true, 12), e => e.HorizontalAlignment = HorizontalAlignment.Center),
                With(WindowDetail(account, window, phrase: true), e => e.TextAlignment = TextAlignment.Center));
        UIElement? details = detailRows > 0 && account.Status != AccountStatus.NeedsLogin ? DetailBars(account, 5) : null;
        var detailHeight = detailRows * 14 + Math.Max(0, detailRows - 1) * 4;

        return Rows(
            (Px(17), name),
            (Px(18), pill),
            (Star, null),
            (Auto, Ring(account, ringSize, Math.Max(7, ringSize / 9.5), ringSize > 100 ? 26 : ringSize > 80 ? 21 : 17, showsName: true)),
            (Px(4), null),
            (Px(16), primaryReset is null ? null : Fit(primaryReset)),
            (Px(6), null),
            (Px(32), secondary),
            (Px(detailRows > 0 ? 6 : 0), null),
            (Px(detailHeight), details),
            (Star, null),
            (Px(22), StatusOrPace(account)));
    }

    /// <summary>One row per account, with the percentages lined up on the right for comparison.</summary>
    private FrameworkElement LargeList(IReadOnlyList<AccountSnapshot> accounts)
    {
        double ringSize = accounts.Count switch { <= 3 => 52, 4 => 46, 5 => 38, _ => 34 };
        var dense = accounts.Count > 4;
        var list = new UniformGrid { Columns = 1, Rows = accounts.Count };
        foreach (var account in accounts)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = Star });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ring = Ring(account, ringSize, Math.Max(4, ringSize / 9), 14, showsPercent: false);
            ring.Margin = new Thickness(0, 0, 10, 0);
            ring.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(ring);

            var text = VStack(dense ? 1 : 2, Title(account, 13));
            foreach (var line in ListSubtitle(account, dense)) text.Children.Add(line);
            text.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            if (account.ShowsNumbers())
            {
                var numbers = VStack(2);
                foreach (var window in account.DisplayWindows())
                {
                    var percent = T(Format.Percent(window.Percent), 12, P.Text(window.Percent), P.Weight(window.Percent), TextAlignment.Right);
                    percent.MinWidth = 38;
                    var line = HStack(4, CriticalMark(window.Percent), T(P.Name(window), 12, P.Secondary), percent);
                    line.HorizontalAlignment = HorizontalAlignment.Right;
                    numbers.Children.Add(line);
                }
                numbers.VerticalAlignment = VerticalAlignment.Center;
                numbers.Margin = new Thickness(10, 0, 0, 0);
                Grid.SetColumn(numbers, 2);
                row.Children.Add(numbers);
            }
            list.Children.Add(new Border { BorderBrush = P.Divider, BorderThickness = new Thickness(0, 1, 0, 0), Child = row });
        }
        return list;
    }

    /// <summary>The status, or the pace warning if there is one, above every window's reset.</summary>
    private IEnumerable<UIElement> ListSubtitle(AccountSnapshot account, bool dense)
    {
        if (account.DisplayState(c.Now) != AccountDisplayState.Current)
        {
            yield return StatusLabel(account);
            yield break;
        }
        if (account.DisplayPrimary() is { Label: "extra_usage" } extraWindow)
        {
            yield return WindowDetail(account, extraWindow);
            yield break;
        }
        var pace = new PaceStatus(account, c.Now, c.Lang);
        if (pace.Kind is PaceKind.Fast or PaceKind.Exhausted)
        {
            var brush = P.Text(pace.Kind == PaceKind.Exhausted ? 100 : 75);
            yield return HStack(4, Icon(Glyph.For(pace.Kind), 10, brush), T(pace.Text, 11, brush));
        }
        else if (pace.Kind == PaceKind.Unknown)
        {
            yield return HStack(4, Icon(Glyph.For(pace.Kind), 10, P.Secondary), T(pace.Text, 11, P.Secondary));
            yield break;
        }
        var windows = account.DisplayWindows();
        if (windows.Count < 2)
            yield return T(ResetText(windows.FirstOrDefault()?.ResetsAt, phrase: true), 11, P.Secondary);
        else if (dense && pace.WarningWindow is not null)
            // A dense row with a warning has one line left: both resets.
            yield return T(string.Join(" · ", windows.Select(w => ResetText(w.ResetsAt, prefix: P.Name(w) + " "))), 11, P.Secondary);
        else
            foreach (var window in windows)
                yield return T(ResetText(window.ResetsAt, phrase: true, prefix: P.Name(window) + " · "), 11, P.Secondary);
    }
}
