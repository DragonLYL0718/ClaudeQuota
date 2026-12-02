using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using QuotaRings.Core;
using QuotaRings.UI;
using Forms = System.Windows.Forms;

namespace QuotaRings.Widget;

/// <summary>Physical-pixel window placement and cursor state, exact across monitors with different scaling.</summary>
internal static class Native
{
    [StructLayout(LayoutKind.Sequential)] public struct PointPx { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RectPx { public int Left, Top, Right, Bottom; public int Width => Right - Left; public int Height => Bottom - Top; public override string ToString() => $"[{Left},{Top} {Width}x{Height}]"; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PointPx point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out RectPx rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    private const uint NoSize = 0x0001, NoZOrder = 0x0004, NoActivate = 0x0010;

    public static void Move(Window window, int x, int y)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero) SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, NoSize | NoZOrder | NoActivate);
    }

    public static RectPx Rect(Window window) =>
        GetWindowRect(new WindowInteropHelper(window).Handle, out var rect) ? rect : default;

    public static PointPx Cursor() => GetCursorPos(out var point) ? point : default;

    /// <summary>The left mouse button is held, wherever the cursor is.</summary>
    public static bool LeftButtonDown => (GetAsyncKeyState(0x01) & 0x8000) != 0;

    public static Forms.Screen Screen(int x, int y) => Forms.Screen.FromPoint(new System.Drawing.Point(x, y));

    /// <summary>Whether the cursor is over the element, with a little slack.</summary>
    public static bool CursorOver(FrameworkElement element, double slack = 2)
    {
        if (!element.IsVisible || PresentationSource.FromVisual(element) is null) return false;
        var cursor = Cursor();
        var point = element.PointFromScreen(new Point(cursor.X, cursor.Y));
        return point.X >= -slack && point.Y >= -slack && point.X <= element.ActualWidth + slack && point.Y <= element.ActualHeight + slack;
    }
}

/// <summary>The numbered badge and the spotlight used while choosing a widget to close from the tray.</summary>
public static class Highlight
{
    private static readonly Duration Speed = TimeSpan.FromMilliseconds(90);

    /// <summary>A round blue badge with a number, hidden until shown.</summary>
    public static Border Badge(double size) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size / 2),
        Background = new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xEB)), BorderBrush = Brushes.White,
        BorderThickness = new Thickness(2), Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = 0.4, Direction = 270 },
        Child = new TextBlock
        {
            Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = size * 0.5,
            FontFamily = Theme.Font, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private static ScaleTransform ScaleOf(UIElement element)
    {
        if (element.RenderTransform is ScaleTransform scale) return scale;
        element.RenderTransform = scale = new ScaleTransform(1, 1);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        return scale;
    }

    /// <summary>A jelly-like wobble: squashed a little, then springing back past its size and settling.</summary>
    public static void Bounce(UIElement element)
    {
        var scale = ScaleOf(element);
        var spring = new ElasticEase { Oscillations = 2, Springiness = 5, EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(650));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.86, 1, duration) { EasingFunction = spring });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.86, 1, duration) { EasingFunction = spring });
    }

    /// <summary>Shrinks and fades the element away, then runs <paramref name="done"/>.</summary>
    public static void Vanish(UIElement element, Action done)
    {
        var scale = ScaleOf(element);
        var duration = new Duration(TimeSpan.FromMilliseconds(170));
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var shrink = new DoubleAnimation(0.25, duration) { EasingFunction = ease };
        shrink.Completed += (_, _) => done();
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.25, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, duration));
    }

    /// <summary>The dark blue veil, with a blue outline, laid over a widget while its number shows.</summary>
    public static readonly Brush Veil = Freeze(new SolidColorBrush(Color.FromArgb(0xC8, 0x0B, 0x1E, 0x40)));
    public static readonly Brush VeilEdge = Freeze(new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xEB)));

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    public static void SetNumber(Border badge, int? number)
    {
        ((TextBlock)badge.Child).Text = number?.ToString() ?? "";
        badge.Visibility = number is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Focused grows a little and stays fully opaque, unfocused turn 30% transparent, null returns to
    /// normal; all eased.</summary>
    public static void Spotlight(UIElement element, bool? focused, double grow = 1.06)
    {
        var scale = ScaleOf(element);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var size = focused == true ? grow : 1;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(size, Speed) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(size, Speed) { EasingFunction = ease });
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(focused switch { true => 1, false => 0.7, _ => 1 }, Speed) { EasingFunction = ease });
    }
}

/// <summary>A ball with one round-capped ring per account, in the account's colour: the arc is its usage.
/// More accounts make more, narrower rings.</summary>
public sealed class BallView : FrameworkElement
{
    private Palette palette = new(false, AppLanguage.System);
    private IReadOnlyList<(double Percent, Color Color)> rings = [];
    private DockEdge? half;

    /// <summary>Docked on this edge only the inner half shows, so each arc runs along that half instead.</summary>
    public DockEdge? Half
    {
        get => half;
        set { if (half != value) { half = value; InvalidateVisual(); } }
    }

    public void Update(Palette palette, IReadOnlyList<(double Percent, Color Color)> rings)
    {
        this.palette = palette;
        this.rings = rings;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var radius = Math.Min(ActualWidth, ActualHeight) / 2;
        if (radius <= 4) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(palette.Background, new Pen(palette.Border, 1), center, radius - 0.5, radius - 0.5);

        var outer = radius - 5;
        var inner = radius * 0.3;
        if (rings.Count == 0)
        {
            dc.DrawEllipse(null, new Pen(palette.Track, 3), center, outer - 1.5, outer - 1.5);
            return;
        }
        var gap = rings.Count > 1 ? Math.Max(1, 3.0 / rings.Count) : 0;
        var width = Math.Min(6.5, (outer - inner - gap * (rings.Count - 1)) / rings.Count);
        for (var i = 0; i < rings.Count; i++)
        {
            var (percent, color) = rings[i];
            var ringRadius = outer - width / 2 - i * (width + gap);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(48, color.R, color.G, color.B)), width), center, ringRadius, ringRadius);
            // Whole: a full turn from twelve o'clock. Half: across the visible half, from one end to the other.
            var (start, clockwise) = half switch
            {
                DockEdge.Right => (0.0, false),
                DockEdge.Left => (0.0, true),
                DockEdge.Top => (270.0, false),
                DockEdge.Bottom => (270.0, true),
                _ => (0.0, true),
            };
            Arc(dc, center, ringRadius, start, Math.Clamp(percent / 100, 0, 1) * (half is null ? 360 : 180), clockwise,
                new SolidColorBrush(color), width);
        }
    }

    /// <summary>An arc with round ends. Angles are in degrees, clockwise from twelve o'clock.</summary>
    public static void Arc(DrawingContext dc, Point center, double radius, double start, double sweep, bool clockwise,
                           Brush brush, double width)
    {
        if (!(sweep > 0)) return;
        sweep = Math.Clamp(sweep, 0.5, 360);
        var pen = new Pen(brush, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (sweep >= 359.9)
        {
            dc.DrawEllipse(null, pen, center, radius, radius);
            return;
        }
        Point At(double degrees)
        {
            var radians = degrees * Math.PI / 180;
            return new Point(center.X + radius * Math.Sin(radians), center.Y - radius * Math.Cos(radians));
        }
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(At(start), false, false);
            context.ArcTo(At(start + (clockwise ? sweep : -sweep)), new Size(radius, radius), 0, sweep > 180,
                          clockwise ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true, true);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }
}

/// <summary>The floating ball: whole while dragged, half hidden against a screen edge when docked.
/// The window is a fixed transparent square, since Windows keeps windows at least ~136 px wide; the
/// transparent part lets clicks through.</summary>
public sealed class BallWindow : Window
{
    public const double Diameter = 56;
    private const double Frame = 140;

    private readonly Canvas canvas;
    /// <summary>Holds the ball, its veil and badge, so they slide out of the edge together.</summary>
    private readonly Canvas group = new() { Width = Frame, Height = Frame };
    private readonly TranslateTransform slide = new();
    private readonly BallView view;
    private readonly Border badge = Highlight.Badge(26);
    private readonly System.Windows.Shapes.Ellipse veil = new()
    {
        Width = Diameter, Height = Diameter, Fill = Highlight.Veil, Stroke = Highlight.VeilEdge, StrokeThickness = 2,
        IsHitTestVisible = false, Visibility = Visibility.Collapsed,
    };
    private DockEdge? edge;
    private bool pressed;
    private Native.PointPx pressCursor;

    /// <summary>The ball was pressed and moved: the owner tracks the drag from here.</summary>
    public event Action? DragRequested;
    public event Action? Clicked;
    public event Action? MenuRequested;

    public FrameworkElement Shape => view;

    public BallWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = Frame;
        Height = Frame;
        Title = Lang.Tr("额度环", "Quota Rings");
        view = new BallView
        {
            Width = Diameter, Height = Diameter, Cursor = Cursors.Hand,
            Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 1, Opacity = 0.3, Direction = 270 },
        };
        canvas = new Canvas { Width = Frame, Height = Frame, ClipToBounds = true };
        group.Children.Add(view);
        group.Children.Add(veil);
        group.Children.Add(badge);
        group.RenderTransform = slide;
        canvas.Children.Add(group);
        Content = canvas;
    }

    /// <summary>A see-through, click-through ball that previews where a drop will dock.</summary>
    public static BallWindow Preview() => new() { Opacity = 0.45, IsHitTestVisible = false };

    public void ShowNumber(int? number)
    {
        Highlight.SetNumber(badge, number);
        veil.Visibility = number is null ? Visibility.Collapsed : Visibility.Visible;
        PlaceBadge();
    }

    /// <summary>The ball is small, so it grows more than a window to show that it is the one. A docked half
    /// ball also slides out of the edge until three quarters of it show.</summary>
    public void Spotlight(bool? focused)
    {
        var grow = edge is null ? 1.18 : 1.3;
        Highlight.Spotlight(view, focused, grow);
        Highlight.Spotlight(veil, focused, grow);
        var reach = focused == true ? grow * Diameter / 4 : 0;
        var (dx, dy) = edge switch
        {
            DockEdge.Left => (reach, 0.0),
            DockEdge.Right => (-reach, 0.0),
            DockEdge.Top => (0.0, reach),
            DockEdge.Bottom => (0.0, -reach),
            _ => (0.0, 0.0),
        };
        var speed = new Duration(TimeSpan.FromMilliseconds(90));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, speed) { EasingFunction = ease });
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, speed) { EasingFunction = ease });
    }

    /// <summary>The veil alone, without a number: shown while another widget hovers over it to merge.</summary>
    public void ShowVeil(bool on)
    {
        if (badge.Visibility == Visibility.Visible) return;
        veil.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Bounce() => Highlight.Bounce(view);

    /// <summary>The whole ball, as a picture at screen resolution.</summary>
    public BitmapSource Picture()
    {
        var scale = Scale;
        var size = (int)Math.Round(Diameter * scale);
        var picture = new RenderTargetBitmap(size, size, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            context.DrawRectangle(new VisualBrush(view), null, new Rect(0, 0, Diameter, Diameter));
        picture.Render(visual);
        picture.Freeze();
        return picture;
    }

    /// <summary>Where the whole ball is on screen, in pixels, including a half beyond the edge.</summary>
    internal Native.RectPx BallRect()
    {
        var corner = view.PointToScreen(new Point(0, 0));
        var size = (int)Math.Round(Diameter * Scale);
        return new Native.RectPx { Left = (int)corner.X, Top = (int)corner.Y, Right = (int)corner.X + size, Bottom = (int)corner.Y + size };
    }

    public void Vanish(Action done) => Highlight.Vanish(view, done);

    /// <summary>The badge sits in the middle of the visible part of the ball.</summary>
    private void PlaceBadge()
    {
        var left = Canvas.GetLeft(view) + Diameter / 2;
        var top = Canvas.GetTop(view) + Diameter / 2;
        var quarter = Diameter / 4;
        switch (edge)
        {
            case DockEdge.Left: left += quarter; break;
            case DockEdge.Right: left -= quarter; break;
            case DockEdge.Top: top += quarter; break;
            case DockEdge.Bottom: top -= quarter; break;
        }
        Canvas.SetLeft(badge, left - badge.Width / 2);
        Canvas.SetTop(badge, top - badge.Height / 2);
        Canvas.SetLeft(veil, Canvas.GetLeft(view));
        Canvas.SetTop(veil, Canvas.GetTop(view));
    }

    private double Scale => VisualTreeHelper.GetDpi(this).DpiScaleX;
    private int FramePx => (int)Math.Round(Frame * Scale);
    public int RadiusPx => (int)Math.Round(Diameter / 2 * Scale);

    public void Update(Palette palette, IReadOnlyList<(double Percent, Color Color)> rings) => view.Update(palette, rings);

    private void Place(double ballLeft, double ballTop, int x, int y)
    {
        Canvas.SetLeft(view, ballLeft);
        Canvas.SetTop(view, ballTop);
        PlaceBadge();
        if (!IsVisible) Show();
        Native.Move(this, x, y);
    }

    /// <summary>The whole ball centred on a pixel point, as while it is dragged.</summary>
    public void ShowWhole(int x, int y)
    {
        var centre = (Frame - Diameter) / 2;
        view.Half = null;
        this.edge = null;
        Place(centre, centre, x - FramePx / 2, y - FramePx / 2);
    }

    /// <summary>Half the ball, its centre on the edge of the work area at <paramref name="along"/> pixels.</summary>
    public void ShowDocked(DockEdge edge, System.Drawing.Rectangle area, int along)
    {
        var centre = (Frame - Diameter) / 2;
        var half = Diameter / 2;
        var frame = FramePx;
        view.Half = edge;
        this.edge = edge;
        switch (edge)
        {
            case DockEdge.Left: Place(-half, centre, area.Left, along - frame / 2); break;
            case DockEdge.Top: Place(centre, -half, along - frame / 2, area.Top); break;
            case DockEdge.Bottom: Place(centre, Frame - half, along - frame / 2, area.Bottom - frame); break;
            default: Place(Frame - half, centre, area.Right - frame, along - frame / 2); break;
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        pressed = true;
        pressCursor = Native.Cursor();
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!pressed) return;
        // Only the threshold is checked here; the window never moves under a captured mouse.
        var cursor = Native.Cursor();
        if (Math.Abs(cursor.X - pressCursor.X) < 4 && Math.Abs(cursor.Y - pressCursor.Y) < 4) return;
        pressed = false;
        ReleaseMouseCapture();
        DragRequested?.Invoke();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!pressed) return;
        pressed = false;
        ReleaseMouseCapture();
        Clicked?.Invoke();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        e.Handled = true;
        MenuRequested?.Invoke();
    }
}
