using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using QuotaRings.Core;
using QuotaRings.UI;

namespace QuotaRings.Widget;

/// <summary>A floating desktop widget. Click it to turn the page, right-click for options. How a drag ends
/// depends on its snap mode: in ball mode it shrinks to a ball while dragged, docks half-hidden on a
/// nearby screen edge and opens while the mouse is over it; in window mode it aligns with nearby edges.</summary>
public sealed class WidgetWindow : Window
{
    private const double ShadowMargin = 12;
    /// <summary>A window dropped this close to an edge aligns with it.</summary>
    private const double WindowSnapDistance = 24;
    /// <summary>A window dropped this close to an edge, or past it, tucks into a half circle there.</summary>
    private const double WindowDockDistance = 16;
    /// <summary>A ball dropped this close to an edge docks on it.</summary>
    private const double BallSnapDistance = 40;
    /// <summary>Gap between an open docked widget and its ball.</summary>
    private const double BallGap = 4;
    private static readonly TimeSpan CloseDelay = TimeSpan.FromMilliseconds(150);

    private readonly AppModel model;
    private readonly AppController controller;
    private readonly Border card;
    private readonly ContextMenu menu = new();
    private readonly DispatcherTimer ticker;
    /// <summary>Watches the cursor while docked: mouse enter and leave events are unreliable for windows
    /// that never take the focus, and the docked widget opens and closes by hover.</summary>
    private readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(40) };
    /// <summary>Follows the cursor while the ball is dragged. Polling the cursor and button, instead of
    /// moving a window under a captured mouse, cannot feed back into itself.</summary>
    private readonly DispatcherTimer drag = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(8) };
    private WidgetConfig config;
    private BallWindow? ball;
    /// <summary>The see-through half circle shown while a drop would dock.</summary>
    private BallWindow? preview;
    private readonly Grid root = new();
    private readonly Border badge = Highlight.Badge(48);
    /// <summary>Greys the card while its number shows, so the number stands out.</summary>
    private readonly Border veil = new()
    {
        Background = Highlight.Veil, BorderBrush = Highlight.VeilEdge, BorderThickness = new Thickness(2),
        Margin = new Thickness(ShadowMargin), IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };
    private Palette palette = new(false, AppLanguage.System);
    private IReadOnlyList<(double Percent, Color Color)> rings = [];
    private int page;
    private Point? pressPoint;
    private bool open;
    private bool dragging;
    /// <summary>Set while the window itself (not the ball) follows the cursor: the cursor's offset in it.</summary>
    private (int X, int Y)? windowGrip;
    private DateTime? outsideSince;
    /// <summary>Just docked under the cursor: hovering opens the widget only after the cursor has left once.</summary>
    private bool waitForLeave;
    /// <summary>Another widget under the cursor while dragging: dropping merges into it.</summary>
    private WidgetWindow? mergeTarget;

    public Guid Id => config.Id;
    public WidgetConfig Config => config;

    public WidgetWindow(AppModel model, AppController controller, WidgetConfig config)
    {
        this.model = model;
        this.controller = controller;
        this.config = config;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = Lang.Tr("额度环", "Quota Rings");
        FontFamily = Theme.Font;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        card = new Border
        {
            CornerRadius = new CornerRadius(18), Padding = new Thickness(14, 12, 14, 12),
            BorderThickness = new Thickness(1), Margin = new Thickness(ShadowMargin),
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.22, Direction = 270 },
        };
        root.Children.Add(card);
        root.Children.Add(veil);
        badge.HorizontalAlignment = HorizontalAlignment.Center;
        badge.VerticalAlignment = VerticalAlignment.Center;
        root.Children.Add(badge);
        Content = root;
        ContextMenu = menu;
        ContextMenuOpening += (_, _) => BuildMenu();
        menu.Closed += (_, _) => outsideSince = null;

        ticker = new DispatcherTimer(DispatcherPriority.Background);
        ticker.Tick += (_, _) => Render();
        watch.Tick += (_, _) => Watch();
        drag.Tick += (_, _) => FollowDrag();
        model.Changed += OnModelChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        Closed += (_, _) =>
        {
            ticker.Stop();
            watch.Stop();
            drag.Stop();
            ball?.Close();
            preview?.Close();
            model.Changed -= OnModelChanged;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        };
        Loaded += (_, _) => { if (!config.Docked && !open) PlaceOnScreen(); };
        // The window sizes itself to its content; an open docked widget stays beside its ball.
        SizeChanged += (_, _) => { if (open) PlaceOpen(); };
        Apply(config);
    }

    private void OnModelChanged() => Dispatcher.BeginInvoke(Render);
    private void OnPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e) => Dispatcher.BeginInvoke(Render);

    /// <summary>A monitor was added, removed or rearranged: put the ball back on a real edge.</summary>
    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (config.Docked && !dragging) Dock(config.DockEdge ?? DockEdge.Right, config.DockX, config.DockY);
    });

    /// <summary>Shows the widget, or only its ball when docked.</summary>
    public void Present()
    {
        if (config.Docked) Dock(config.DockEdge ?? DockEdge.Right, config.DockX, config.DockY);
        else Show();
    }

    /// <summary>Shows these accounts from now on.</summary>
    public void SetAccounts(IReadOnlyList<string> accounts)
    {
        page = 0;
        Save(config with { Accounts = accounts.ToList() });
    }

    /// <summary>Raises the windows meant to stay on top above other apps' always-on-top windows.</summary>
    public void KeepOnTop()
    {
        if (dragging) return;
        if (IsVisible && Topmost) ZOrder.KeepOnTop(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        if (ball is { IsVisible: true } b) ZOrder.KeepOnTop(new System.Windows.Interop.WindowInteropHelper(b).Handle);
    }

    /// <summary>Brings the widget into view, and with <paramref name="pinOnTop"/> keeps it always on top. A
    /// docked one opens beside its ball and stays open as a window until it is dragged back to an edge.</summary>
    public void Reveal(bool pinOnTop = false)
    {
        Note($"reveal (pinOnTop={pinOnTop}) docked={config.Docked}  by {Journal.Callers()}");
        if (pinOnTop && !config.Topmost) Save(config with { Topmost = true });
        if (config.Docked)
        {
            Dock(config.DockEdge ?? DockEdge.Right, config.DockX, config.DockY);
            Open();
            watch.Stop();
            open = false;
            ball?.Hide();
            Save(config with { Docked = false });
            model.SaveWidget(config = config with { Left = Left, Top = Top });
        }
        Show();
        Activate();
    }

    /// <summary>The number shown while choosing a widget to close from the tray; null hides it.</summary>
    public void ShowNumber(int? number)
    {
        Highlight.SetNumber(badge, number);
        veil.CornerRadius = new CornerRadius(18 * config.Scale);
        veil.Visibility = number is null ? Visibility.Collapsed : Visibility.Visible;
        ball?.ShowNumber(number);
    }

    /// <summary>The windows of this widget currently on screen: the window, its ball, or both.</summary>
    public IEnumerable<Window> Surfaces => new Window?[] { this, ball }.OfType<Window>().Where(w => w.IsVisible);

    /// <summary>The widget under the pointer in the close menu grows a little; the others fade.</summary>
    public void Spotlight(bool? focused)
    {
        Highlight.Spotlight(root, focused);
        ball?.Spotlight(focused);
        // Back to how hover left it once the close menu lets go.
        if (focused is null) SyncBallSize(force: true);
    }

    private void Note(string message) => Journal.Log(config.Id, message);

    private static string Px(Native.PointPx p) => $"({p.X},{p.Y})";

    private void Apply(WidgetConfig next)
    {
        if (config is not null && next.Docked != config.Docked)
            Journal.Log(next.Id, $"docked {config.Docked} -> {next.Docked}  by {Journal.Callers()}");
        config = next;
        // No longer docked: its ball goes, so it cannot be left behind on the edge.
        if (!config.Docked && !dragging && ball is { IsVisible: true } leftover)
        {
            watch.Stop();
            open = false;
            leftover.Hide();
            SyncBallSize(force: true);
        }
        // In ball mode the widget is always on top; otherwise it is the user's choice.
        Topmost = config.Snap == SnapMode.Ball || config.Topmost || config.Docked;
        card.LayoutTransform = new ScaleTransform(config.Scale, config.Scale);
        var size = WidgetRenderer.SizeOf(config.Size);
        card.Width = size.Width;
        card.Height = size.Height;
        Render();
    }

    private void Save(WidgetConfig next)
    {
        Apply(next);
        model.SaveWidget(config);
    }

    private double Scale => VisualTreeHelper.GetDpi(this).DpiScaleX;
    private int MarginPx => (int)Math.Round(ShadowMargin * Scale);

    private void PlaceOnScreen()
    {
        var area = SystemParameters.WorkArea;
        if (config.Left is { } left && config.Top is { } top
            && left + ActualWidth > SystemParameters.VirtualScreenLeft + 40
            && left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 40
            && top > SystemParameters.VirtualScreenTop - 20
            && top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40)
        {
            Left = left;
            Top = top;
            // A window saved partly off screen comes back against the edge.
            if (config.Snap == SnapMode.Window)
            {
                SnapToEdges();
                model.SaveWidget(config = config with { Left = Left, Top = Top });
            }
            return;
        }
        // New widgets cascade down from the top right corner of the screen.
        var offset = controller.WidgetCount - 1;
        Left = area.Right - ActualWidth - 8;
        Top = area.Top + 8 + offset * 36;
        model.SaveWidget(config = config with { Left = Left, Top = Top });
    }

    // The ball

    private BallWindow EnsureBall()
    {
        if (ball is not null) return ball;
        ball = new BallWindow { Owner = controller.Host };
        ball.DragRequested += StartBallDrag;
        ball.Clicked += ExpandToWindow;
        ball.MenuRequested += () =>
        {
            BuildMenu();
            menu.PlacementTarget = ball;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        };
        Render();
        return ball;
    }

    /// <summary>A click on the docked ball turns it into a window: where the hover opened it, or else
    /// centred on the ball. It stays a window until it is dragged back to an edge.</summary>
    private void ExpandToWindow()
    {
        Note($"ball clicked: cursor {Px(Native.Cursor())} docked={config.Docked} open={open} visible={IsVisible} dragging={dragging}");
        if (!config.Docked || dragging) return;
        if (!(open && IsVisible))
        {
            if (config.DockX is { } x && config.DockY is { } y)
            {
                Undock(x, y);
                // Once the newly shown window has been laid out, so the wobble shows.
                Dispatcher.BeginInvoke(() => Highlight.Bounce(root), DispatcherPriority.Loaded);
            }
            return;
        }
        // Leaving docked mode also puts the ball away.
        Save(config with { Docked = false });
        model.SaveWidget(config = config with { Left = Left, Top = Top });
        Highlight.Bounce(root);
    }

    /// <summary>Hides the window and lets a whole ball follow the cursor until the button is released.</summary>
    private void StartBallDrag()
    {
        if (dragging) return;
        Note($"ball drag start: cursor {Px(Native.Cursor())} open={open}");
        dragging = true;
        watch.Stop();
        open = false;
        Hide();
        var cursor = Native.Cursor();
        EnsureBall().ShowWhole(cursor.X, cursor.Y);
        drag.Start();
    }

    private void FollowDrag()
    {
        var cursor = Native.Cursor();
        if (windowGrip is { } grip)
        {
            if (Native.LeftButtonDown)
            {
                Native.Move(this, cursor.X - grip.X, cursor.Y - grip.Y);
                TrackMergeTarget();
                if (config.Snap == SnapMode.Ball) PreviewDock(mergeTarget is null ? WindowDockEdge() : null);
                return;
            }
            drag.Stop();
            dragging = false;
            windowGrip = null;
            preview?.Hide();
            Note($"window drop: cursor {Px(cursor)} window {Native.Rect(this)} mergeTarget={(mergeTarget is null ? "none" : mergeTarget.Id.ToString()[..4])}");
            if (TakeMergeTarget() is { } windowTarget)
            {
                controller.Merge(this, windowTarget);
                return;
            }
            WindowDropped();
            return;
        }
        var radius = ball?.RadiusPx ?? 0;
        var near = NearEdge(cursor.X - radius, cursor.Y - radius, cursor.X + radius, cursor.Y + radius, BallSnapDistance);
        if (Native.LeftButtonDown)
        {
            ball?.ShowWhole(cursor.X, cursor.Y);
            TrackMergeTarget();
            PreviewDock(mergeTarget is null && near is { } e ? (e, cursor.X, cursor.Y) : null);
            return;
        }
        drag.Stop();
        dragging = false;
        preview?.Hide();
        Note($"ball drop: cursor {Px(cursor)} nearEdge={near?.ToString() ?? "none"} mergeTarget={(mergeTarget is null ? "none" : mergeTarget.Id.ToString()[..4])}");
        if (TakeMergeTarget() is { } into)
        {
            controller.Merge(this, into);
            return;
        }
        // Dropped near an edge it docks there; anywhere else it opens back into the window.
        if (near is { } edge) Dock(edge, cursor.X, cursor.Y);
        else Undock(cursor.X, cursor.Y);
    }

    /// <summary>The edge the window would dock on if dropped now, with its centre.</summary>
    private (DockEdge Edge, int X, int Y)? WindowDockEdge()
    {
        var rect = Native.Rect(this);
        var margin = MarginPx;
        return NearEdge(rect.Left + margin, rect.Top + margin, rect.Right - margin, rect.Bottom - margin, WindowDockDistance) is { } edge
            ? (edge, rect.Left + rect.Width / 2, rect.Top + rect.Height / 2) : null;
    }

    /// <summary>Shows the see-through half circle where a drop would dock, or hides it.</summary>
    private void PreviewDock((DockEdge Edge, int X, int Y)? target)
    {
        if (target is not { } t)
        {
            preview?.Hide();
            return;
        }
        if (preview is null)
        {
            preview = BallWindow.Preview();
            preview.Owner = controller.Host;
        }
        preview.Update(palette, rings);
        var (area, along, _, _) = DockSpot(t.Edge, t.X, t.Y, preview.RadiusPx);
        preview.ShowDocked(t.Edge, area, along);
    }

    /// <summary>Where a ball docks on an edge for a pixel point: the work area, its position along the edge
    /// (kept clear of the corners) and its centre.</summary>
    private static (System.Drawing.Rectangle Area, int Along, int X, int Y) DockSpot(DockEdge edge, int px, int py, int radius)
    {
        var area = Native.Screen(px, py).WorkingArea;
        var along = edge is DockEdge.Left or DockEdge.Right
            ? Math.Clamp(py, area.Top + radius, Math.Max(area.Top + radius, area.Bottom - radius))
            : Math.Clamp(px, area.Left + radius, Math.Max(area.Left + radius, area.Right - radius));
        var (cx, cy) = edge switch
        {
            DockEdge.Left => (area.Left, along),
            DockEdge.Top => (along, area.Top),
            DockEdge.Bottom => (along, area.Bottom),
            _ => (area.Right, along),
        };
        return (area, along, cx, cy);
    }

    /// <summary>The nearest edge of the monitor's work area within <paramref name="distance"/> of a pixel
    /// rectangle, or past it. Edges shared with another monitor don't count: the hidden half would show there.</summary>
    private DockEdge? NearEdge(int left, int top, int right, int bottom, double distance)
    {
        int x = (left + right) / 2, y = (top + bottom) / 2;
        var screen = Native.Screen(x, y);
        var area = screen.WorkingArea;
        var gaps = new (DockEdge Edge, int Gap, System.Drawing.Point Beyond)[]
        {
            (DockEdge.Left, left - area.Left, new(area.Left - 2, y)),
            (DockEdge.Right, area.Right - right, new(area.Right + 1, y)),
            (DockEdge.Top, top - area.Top, new(x, area.Top - 2)),
            (DockEdge.Bottom, area.Bottom - bottom, new(x, area.Bottom + 1)),
        };
        var threshold = distance * Scale;
        foreach (var (edge, gap, beyond) in gaps.OrderBy(g => g.Gap))
        {
            if (gap > threshold) return null;
            var shared = System.Windows.Forms.Screen.AllScreens.Any(s => !s.Equals(screen) && s.Bounds.Contains(beyond));
            if (!shared) return edge;
        }
        return null;
    }

    /// <summary>Docks half-hidden on an edge of the monitor containing the pixel point, at its height along the edge.</summary>
    private void Dock(DockEdge edge, int? x, int? y)
    {
        var primary = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        var px = x ?? primary.Right - 1;
        var py = y ?? primary.Top + primary.Height / 3;
        var b = EnsureBall();
        var (area, along, cx, cy) = DockSpot(edge, px, py, b.RadiusPx);
        Note($"dock {edge} at ({cx},{cy}) cursor {Px(Native.Cursor())}  by {Journal.Callers()}");
        open = false;
        Hide();
        Save(config with { Docked = true, DockEdge = edge, DockX = cx, DockY = cy });
        b.ShowDocked(edge, area, along);
        SyncBallSize(force: true);
        outsideSince = null;
        waitForLeave = true;
        watch.Start();
    }

    /// <summary>Back to a window, centred on a pixel point and kept on its monitor.</summary>
    private void Undock(int x, int y)
    {
        Note($"undock to window centred at ({x},{y})  by {Journal.Callers()}");
        watch.Stop();
        open = false;
        ball?.Hide();
        Save(config with { Docked = false });
        if (!IsVisible)
        {
            Left = -32000;
            Top = -32000;
            Show();
        }
        UpdateLayout();
        var rect = Native.Rect(this);
        var area = Native.Screen(x, y).WorkingArea;
        var margin = MarginPx;
        Native.Move(this,
            Math.Clamp(x - rect.Width / 2, area.Left - margin, Math.Max(area.Left - margin, area.Right - rect.Width + margin)),
            Math.Clamp(y - rect.Height / 2, area.Top - margin, Math.Max(area.Top - margin, area.Bottom - rect.Height + margin)));
        model.SaveWidget(config = config with { Left = Left, Top = Top });
    }

    /// <summary>Docks on whichever edge of its monitor the window is closest to.</summary>
    private void DockNearest()
    {
        var rect = Native.Rect(this);
        int x = rect.Left + rect.Width / 2, y = rect.Top + rect.Height / 2;
        var edge = NearEdge(x, y, x, y, double.MaxValue / 4) ?? DockEdge.Right;
        Dock(edge, x, y);
    }

    // Opening a docked widget beside its ball

    private void Open()
    {
        if (!config.Docked || ball is null || dragging) return;
        if (!open)
        {
            Note($"open beside ball  by {Journal.Callers()}");
            open = true;
            if (!IsVisible)
            {
                // Show it out of sight first, so it is measured before being placed.
                Left = -32000;
                Top = -32000;
                Show();
                UpdateLayout();
            }
            PlaceOpen();
        }
        outsideSince = null;
    }

    private void PlaceOpen()
    {
        if (!config.Docked || ball is null || config.DockX is not { } cx || config.DockY is not { } cy) return;
        var rect = Native.Rect(this);
        if (rect.Width == 0) return;
        var area = Native.Screen(cx, cy).WorkingArea;
        var margin = MarginPx;
        var reach = ball.RadiusPx + (int)Math.Round(BallGap * Scale);
        var (x, y) = config.DockEdge switch
        {
            DockEdge.Left => (area.Left + reach - margin, cy - rect.Height / 2),
            DockEdge.Top => (cx - rect.Width / 2, area.Top + reach - margin),
            DockEdge.Bottom => (cx - rect.Width / 2, area.Bottom - reach - rect.Height + margin),
            _ => (area.Right - reach - rect.Width + margin, cy - rect.Height / 2),
        };
        Native.Move(this,
            Math.Clamp(x, area.Left - margin, Math.Max(area.Left - margin, area.Right - rect.Width + margin)),
            Math.Clamp(y, area.Top - margin, Math.Max(area.Top - margin, area.Bottom - rect.Height + margin)));
    }

    /// <summary>Opens on hover, and closes once the cursor has stayed away from the widget and its ball.</summary>
    private void Watch()
    {
        if (!config.Docked || ball is null || dragging) return;
        var overBall = Native.CursorOver(ball.Shape);
        if (!open)
        {
            if (waitForLeave) waitForLeave = overBall;
            else if (overBall && !Native.LeftButtonDown && !menu.IsOpen)
            {
                Note($"hover open: cursor {Px(Native.Cursor())} over ball {ball.BallRect()}");
                Open();
            }
        }
        else if (menu.IsOpen || overBall || Native.CursorOver(card, 4))
        {
            outsideSince = null;
        }
        else
        {
            outsideSince ??= DateTime.UtcNow;
            if (DateTime.UtcNow - outsideSince >= CloseDelay)
            {
                Note($"hover close: cursor {Px(Native.Cursor())} left");
                open = false;
                Hide();
            }
        }
        SyncBallSize();
    }

    /// <summary>Whether the half ball is shown peeking out further.</summary>
    private bool ballGrown;

    /// <summary>The half ball peeks out further exactly while its widget is open beside it, however it opened
    /// or closed; checked on every tick rather than set at each place that opens or closes it.</summary>
    private void SyncBallSize(bool force = false)
    {
        var grow = open && IsVisible && config.Docked;
        if (!force && grow == ballGrown) return;
        ballGrown = grow;
        ball?.Spotlight(grow ? true : null);
    }

    // Rendering

    private IReadOnlyList<AccountSnapshot> Selected(out bool selectionMissing)
    {
        var all = model.DisplaySnapshots();
        var chosen = config.Accounts.Where(id => all.Any(a => a.Id == id)).ToList();
        selectionMissing = config.Accounts.Count > 0 && chosen.Count == 0 && all.Count > 0;
        return Display.Select(all, chosen);
    }

    private void Render()
    {
        palette = new Palette(Theme.IsDark, model.Language);
        var now = DateTimeOffset.Now;
        var accounts = Selected(out var selectionMissing);
        // Every account keeps its colour, by its place in Settings, whichever accounts this widget shows.
        var order = model.Accounts.Select((a, i) => (Id: a.Id.ToString(), Index: i)).ToDictionary(p => p.Id, p => p.Index);
        var colors = accounts.ToDictionary(a => a.Id, a => palette.AccountColor(order.GetValueOrDefault(a.Id)));
        rings = selectionMissing ? [] : BallRings(accounts, colors);
        ball?.Update(palette, rings);

        var context = new RenderContext(palette, now, model.ShowSeconds, model.IsRefreshing)
        {
            AccountColors = config.Snap == SnapMode.Ball ? colors : null,
        };
        var renderer = new WidgetRenderer(context);
        card.Background = palette.Background;
        card.BorderBrush = palette.Border;
        if (accounts.Count == 0 || selectionMissing)
        {
            card.Child = renderer.Empty(selectionMissing);
        }
        else
        {
            var pages = Display.Pages(accounts, WidgetRenderer.Capacity(config.Size));
            page = Math.Clamp(page, 0, pages.Count - 1);
            card.Child = renderer.Build(config.Size, pages[page], page, pages.Count,
                pages.Select(p => p.Max(a => a.PeakPercent)).ToList(), () => _ = model.RefreshAllAsync());
        }
        // Tick every second while a ticking timer is shown, otherwise twice a minute.
        var interval = TimeSpan.FromSeconds(model.ShowSeconds ? 1 : 30);
        if (ticker.Interval != interval || !ticker.IsEnabled)
        {
            ticker.Interval = interval;
            ticker.Start();
        }
    }

    /// <summary>One account: its own ball, the shorter window outside and the longer one inside, both in its
    /// colour (the inner one lighter). Several: one ring each, its tightest window, the limit it hits first.</summary>
    internal static IReadOnlyList<(double Percent, Color Color)> BallRings(IReadOnlyList<AccountSnapshot> accounts,
                                                                        IReadOnlyDictionary<string, Color> colors)
    {
        var shown = accounts.Where(a => a.ShowsNumbers()).ToList();
        if (accounts.Count == 1 && shown.Count == 1)
        {
            var color = colors[shown[0].Id];
            var lighter = Color.FromArgb(0x99, color.R, color.G, color.B);
            return shown[0].DisplayWindows().Take(2).Select((w, i) => (w.Percent, i == 0 ? color : lighter)).ToList();
        }
        return shown.Select(a => (a.DisplayWindows().Max(w => w.Percent), colors[a.Id])).ToList();
    }

    /// <summary>A little jelly wobble, e.g. when the widget has just been created.</summary>
    public void Pop() => Dispatcher.BeginInvoke(() =>
    {
        if (IsVisible) Highlight.Bounce(root);
        else ball?.Bounce();
    }, DispatcherPriority.Loaded);

    // Splitting: AIs torn off into widgets of their own, like paper.

    /// <summary>For checking the menu without a mouse (QUOTARINGS_DEMO=menu).</summary>
    internal void OpenMenuForDemo()
    {
        BuildMenu();
        menu.PlacementTarget = this;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Right;
        menu.StaysOpen = true;
        menu.IsOpen = true;
    }

    /// <summary>For checking the tear animation without a mouse (QUOTARINGS_DEMO=split).</summary>
    internal void SplitForDemo() => Split(config.Accounts.Select(a => new List<string> { a }).ToList());

    /// <summary>Tears the widget into one widget per group, one above the other. This one keeps the first group.</summary>
    private void Split(IReadOnlyList<List<string>> groups)
    {
        if (groups.Count < 2) return;
        if (config.Docked && ball is { IsVisible: true })
        {
            // Opened beside its ball by hover, it is still a ball: it closes and the ball is cut apart.
            open = false;
            Hide();
            SyncBallSize(force: true);
            SliceBall(groups);
            return;
        }
        if (!IsVisible)
        {
            // A docked ball opens as a window first, then tears.
            Reveal();
            Dispatcher.BeginInvoke(() => Split(groups), DispatcherPriority.Loaded);
            return;
        }
        var rect = Native.Rect(this);
        var scale = Scale;
        var margin = MarginPx;
        var area = Native.Screen(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2).WorkingArea;
        // One above the other from where it stands, moved up as a group if they would run off the screen.
        var step = rect.Height - 2 * margin + (int)Math.Round(12 * scale);
        var spill = rect.Top + (groups.Count - 1) * step + rect.Height - margin - area.Bottom;
        var first = Math.Max(area.Top - margin, rect.Top - Math.Max(0, spill));
        var targets = Enumerable.Range(0, groups.Count).Select(i => (X: rect.Left, Y: first + i * step)).ToList();

        var picture = new System.Windows.Media.Imaging.RenderTargetBitmap(
            rect.Width, rect.Height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(root);
        picture.Freeze();

        Tear.Play(picture, rect, targets, shown: Hide, landed: () =>
        {
            page = 0;
            Save(config with { Accounts = groups[0], Docked = false });
            Show();
            Native.Move(this, targets[0].X, targets[0].Y);
            model.SaveWidget(config = config with { Left = Left, Top = Top });
            Highlight.Bounce(root);
            for (var i = 1; i < groups.Count; i++)
            {
                var copy = config with
                {
                    Id = Guid.NewGuid(), Accounts = groups[i], Docked = false,
                    Left = targets[i].X / scale, Top = targets[i].Y / scale,
                };
                controller.AddWidget(copy).Pop();
            }
        });
    }

    /// <summary>A docked ball is cut apart instead: its pieces glide along the edge and become balls of their
    /// own, side by side on the same edge. This one keeps the first group, where it is.</summary>
    private void SliceBall(IReadOnlyList<List<string>> groups)
    {
        if (ball is null || config.DockEdge is not { } edge || config.DockX is not { } cx || config.DockY is not { } cy) return;
        var area = Native.Screen(cx, cy).WorkingArea;
        var diameter = ball.RadiusPx * 2;
        var step = diameter + (int)Math.Round(10 * Scale);
        var along = edge is DockEdge.Left or DockEdge.Right;
        // Down (or right) along the edge, moved back as a group if they would run past its end.
        var start = along ? cy : cx;
        var end = along ? area.Bottom : area.Right;
        var spill = start + (groups.Count - 1) * step + ball.RadiusPx - end;
        var first = start - Math.Max(0, spill);
        var targets = Enumerable.Range(0, groups.Count)
            .Select(i => along ? (X: cx, Y: first + i * step) : (X: first + i * step, Y: cy)).ToList();

        var picture = ball.Picture();
        var from = ball.BallRect();
        Slice.Play(picture, from, targets, shown: () => ball.Hide(), landed: () =>
        {
            page = 0;
            Save(config with { Accounts = groups[0] });
            Dock(edge, targets[0].X, targets[0].Y);
            ball.Bounce();
            for (var i = 1; i < groups.Count; i++)
                controller.AddWidget(config with
                {
                    Id = Guid.NewGuid(), Accounts = groups[i], Docked = true, DockEdge = edge,
                    DockX = targets[i].X, DockY = targets[i].Y,
                }).Pop();
        });
    }

    // Merging: dropping a widget (window or ball) on another one combines their accounts into that one.

    /// <summary>Whether the cursor is over this widget's window or its ball.</summary>
    public bool UnderCursor() =>
        (IsVisible && Native.CursorOver(card, 0)) || (ball is { IsVisible: true } b && Native.CursorOver(b.Shape, 0));

    /// <summary>The blue veil, without a number, telling that a drop here merges.</summary>
    public void ShowMergeHint(bool on)
    {
        if (badge.Visibility != Visibility.Visible)
        {
            veil.CornerRadius = new CornerRadius(18 * config.Scale);
            veil.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        ball?.ShowVeil(on);
    }

    private void TrackMergeTarget()
    {
        var target = controller.Widgets.FirstOrDefault(w => w != this && w.UnderCursor());
        if (target == mergeTarget) return;
        mergeTarget?.ShowMergeHint(false);
        target?.ShowMergeHint(true);
        mergeTarget = target;
        // See-through while over a target, so its blue hint shows.
        root.Opacity = target is null ? 1 : 0.55;
    }

    private WidgetWindow? TakeMergeTarget()
    {
        var target = mergeTarget;
        mergeTarget = null;
        target?.ShowMergeHint(false);
        root.Opacity = 1;
        return target;
    }

    /// <summary>Takes in another widget's accounts, in Settings order.</summary>
    public void MergeIn(IReadOnlyList<string> others)
    {
        var order = model.Accounts.Select(a => a.Id.ToString()).ToList();
        var merged = order.Where(id => config.Accounts.Contains(id) || others.Contains(id)).ToList();
        page = 0;
        Save(config with { Accounts = merged });

        // A jelly wobble where it is shown, and a splash in the merged accounts' colours.
        var colors = merged.Select(id => palette.AccountColor(order.IndexOf(id))).ToList();
        int x, y;
        if (IsVisible)
        {
            Highlight.Bounce(root);
            var rect = Native.Rect(this);
            (x, y) = (rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
        }
        else
        {
            ball?.Bounce();
            (x, y) = (config.DockX ?? 0, config.DockY ?? 0);
        }
        Splash.Play(x, y, colors);
    }

    /// <summary>Shrinks away, then runs <paramref name="done"/> (which closes it).</summary>
    public void VanishThen(Action done)
    {
        watch.Stop();
        preview?.Hide();
        if (IsVisible) Highlight.Vanish(root, done);
        else if (ball is { IsVisible: true } b) b.Vanish(done);
        else done();
    }

    // Mouse: a click turns the page, a drag moves the widget.

    private static bool IsButton(object source)
    {
        // Text runs are not visuals; their parent is found through the logical tree.
        for (var element = source as DependencyObject; element is not null;
             element = element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
            if (element is FrameworkElement { Tag: WidgetRenderer.ButtonTag }) return true;
        return false;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        pressPoint = IsButton(e.OriginalSource) ? null : e.GetPosition(this);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (pressPoint is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(this) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        pressPoint = null;
        // The window moves as a window in every mode; only the docked ball shrinks while dragged.
        // Like the ball, it follows the polled cursor until the button is released.
        var cursor = Native.Cursor();
        var rect = Native.Rect(this);
        windowGrip = (cursor.X - rect.Left, cursor.Y - rect.Top);
        Note($"window drag start: cursor {Px(cursor)} window {rect} docked={config.Docked} open={open} snap={config.Snap}");
        dragging = true;
        drag.Start();
    }

    private void WindowDropped()
    {
        if (config.Snap == SnapMode.Ball)
        {
            DroppedInBallMode();
            return;
        }
        if (config.Snap == SnapMode.Window) SnapToEdges();
        model.SaveWidget(config = config with { Left = Left, Top = Top });
    }

    /// <summary>Dropped very close to an edge, or past it, the window tucks into a half circle there;
    /// anywhere else it stays a window where it was dropped.</summary>
    private void DroppedInBallMode()
    {
        var dockTarget = WindowDockEdge();
        Note($"dropped in ball mode: window {Native.Rect(this)} dock edge={(dockTarget is { } t ? $"{t.Edge} at ({t.X},{t.Y})" : "none (not close enough to an outer edge)")}");
        if (dockTarget is { } target)
        {
            Dock(target.Edge, target.X, target.Y);
            return;
        }
        if (config.Docked)
        {
            // An open docked widget pulled away from its edge becomes a free window.
            watch.Stop();
            open = false;
            ball?.Hide();
            Save(config with { Docked = false });
        }
        model.SaveWidget(config = config with { Left = Left, Top = Top });
    }

    /// <summary>Aligns the card with any work area edge it was dropped near or pushed past, horizontally and
    /// vertically, so it never ends up partly off screen.</summary>
    private void SnapToEdges()
    {
        var rect = Native.Rect(this);
        var margin = MarginPx;
        var area = Native.Screen(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2).WorkingArea;
        var threshold = WindowSnapDistance * Scale;
        int left = rect.Left + margin, right = rect.Right - margin, top = rect.Top + margin, bottom = rect.Bottom - margin;
        var x = left <= area.Left + threshold ? area.Left - margin
              : right >= area.Right - threshold ? area.Right - rect.Width + margin : rect.Left;
        var y = top <= area.Top + threshold ? area.Top - margin
              : bottom >= area.Bottom - threshold ? area.Bottom - rect.Height + margin : rect.Top;
        if (x != rect.Left || y != rect.Top) Native.Move(this, x, y);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (pressPoint is null) return;
        pressPoint = null;
        var accounts = Selected(out _);
        var count = Display.Pages(accounts, WidgetRenderer.Capacity(config.Size)).Count;
        if (count <= 1) return;
        page = (page + 1) % count;
        Render();
    }

    // Menu

    private void SetSnap(SnapMode mode)
    {
        if (mode != SnapMode.Ball && config.Docked && config.DockX is { } x && config.DockY is { } y)
        {
            Save(config with { Snap = mode });
            Undock(x, y);
            return;
        }
        Save(config with { Snap = mode });
    }

    private void BuildMenu()
    {
        menu.Items.Clear();
        MenuItem Item(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => action();
            return item;
        }

        menu.Items.Add(Item(model.IsRefreshing ? Lang.Tr("刷新中…", "Refreshing…") : Lang.Tr("立即刷新", "Refresh Now"),
            () => _ = model.RefreshAllAsync(), enabled: !model.IsRefreshing));
        menu.Items.Add(new Separator());

        menu.Items.Add(MenuRows.Segments(Lang.Tr("尺寸", "Size"),
            new[] { (WidgetSize.Small, Lang.Tr("小", "S")), (WidgetSize.Medium, Lang.Tr("中", "M")), (WidgetSize.Large, Lang.Tr("大", "L")) }
                .Select(o => (o.Item2, config.Size == o.Item1, (Action)(() => { page = 0; Save(config with { Size = o.Item1 }); }))).ToList()));
        menu.Items.Add(MenuRows.Segments(Lang.Tr("缩放", "Zoom"),
            new[] { 0.8, 1.0, 1.25, 1.5, 2.0 }
                .Select(z => ($"{z * 100:0}%", Math.Abs(config.Scale - z) < 0.01, (Action)(() => Save(config with { Scale = z })))).ToList()));
        menu.Items.Add(MenuRows.Segments(Lang.Tr("吸附", "Snap"),
            new[] { (SnapMode.Window, Lang.Tr("窗口吸附", "Window")), (SnapMode.Ball, Lang.Tr("悬浮球", "Ball")), (SnapMode.None, Lang.Tr("不吸附", "Off")) }
                .Select(o => (o.Item2, config.Snap == o.Item1, (Action)(() => SetSnap(o.Item1)))).ToList()));
        var ballMode = config.Snap == SnapMode.Ball;
        menu.Items.Add(MenuRows.Switch(Lang.Tr("置顶", "Always on Top"),
            ballMode ? Lang.Tr("悬浮球模式始终置顶", "Always on top in ball mode") : null,
            ballMode || config.Topmost, enabled: !ballMode, on => Save(config with { Topmost = on })));
        if (ballMode)
        {
            if (config.Docked && config.DockX is { } x && config.DockY is { } y)
                menu.Items.Add(Item(Lang.Tr("展开为窗口", "Open as Window"), () => Undock(x, y)));
            else
                menu.Items.Add(Item(Lang.Tr("收起到最近的屏幕边缘", "Hide at Nearest Screen Edge"), DockNearest));
        }

        // Each AI shows in one widget only: tear some off here, or drag widgets together to merge them.
        var mine = config.Accounts;
        if (mine.Count == 2)
        {
            // With two AIs there is only one way to split: no submenu.
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(Lang.Tr("拆分", "Split"), () => Split(mine.Select(a => new List<string> { a }).ToList())));
        }
        else if (mine.Count >= 3)
        {
            menu.Items.Add(new Separator());
            var split = new MenuItem { Header = Lang.Tr("拆分", "Split") };
            foreach (var id in mine)
            {
                var account = model.Accounts.FirstOrDefault(a => a.Id.ToString() == id);
                if (account is null) continue;
                var rest = mine.Where(x => x != id).ToList();
                split.Items.Add(Item(Lang.Tr($"单独分出 {account.Name}", $"Tear Off {account.Name}"), () => Split([rest, [id]])));
            }
            if (mine.Count >= 3)
            {
                split.Items.Add(new Separator());
                split.Items.Add(Item(Lang.Tr("全部分开", "Split All"), () => Split(mine.Select(a => new List<string> { a }).ToList())));
            }
            menu.Items.Add(split);
        }

        // Split up (or some AIs closed): bring every AI back into this one widget.
        if (controller.Widgets.Count > 1 || model.HiddenAccounts.Count > 0)
        {
            if (mine.Count < 2) menu.Items.Add(new Separator());
            menu.Items.Add(Item(Lang.Tr("恢复成一个小组件", "Gather All into This Widget"), () => controller.GatherInto(this)));
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Lang.Tr("关闭这个小组件", "Close This Widget"), () => controller.CloseWidget(this)));
        menu.Items.Add(Item(Lang.Tr("设置…", "Settings…"), controller.ShowSettings));
        menu.Items.Add(Item(Lang.Tr("退出额度环", "Quit Quota Rings"), controller.Quit));
    }
}
