using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace QuotaRings.Widget;

/// <summary>The splash when two widgets merge: a blob swells and melts away, a ripple spreads, and droplets
/// in the merged accounts' colours fly out, fall a little and fade. It never takes clicks.</summary>
public sealed class Splash : Window
{
    private const double Size = 320;
    private static readonly Duration Life = TimeSpan.FromMilliseconds(620);

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);

    private readonly Canvas canvas = new() { Width = Size, Height = Size };

    private Splash()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = Size;
        Height = Size;
        IsHitTestVisible = false;
        Content = canvas;
        SourceInitialized += (_, _) =>
        {
            // WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW: clicks go through, and it stays out of Alt+Tab.
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x20 | 0x80);
        };
    }

    /// <summary>Plays the splash centred on a pixel point.</summary>
    public static void Play(int x, int y, IReadOnlyList<Color> colors)
    {
        if (colors.Count == 0) colors = [Color.FromRgb(0x2F, 0x6F, 0xEB)];
        // Shown invisible and moved first: moving between monitors of different scaling resizes the window,
        // so it is placed again once settled, and only then appears and plays.
        var splash = new Splash { Left = -32000, Top = -32000, Opacity = 0 };
        splash.Show();
        void Centre()
        {
            var frame = (int)Math.Round(Size * VisualTreeHelper.GetDpi(splash).DpiScaleX);
            Native.Move(splash, x - frame / 2, y - frame / 2);
        }
        Centre();
        splash.Dispatcher.BeginInvoke(() =>
        {
            Centre();
            splash.Opacity = 1;
            splash.Animate(colors);
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void Animate(IReadOnlyList<Color> colors)
    {
        var center = Size / 2;
        var random = new Random();
        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };

        // The ripple: a thin ring that spreads and fades.
        var ripple = new Ellipse { Width = 1, Height = 1, StrokeThickness = 3, Stroke = new SolidColorBrush(colors[0]) };
        Place(ripple, center, center);
        Grow(ripple, 1, Size * 0.75, Life, easeOut);
        ripple.BeginAnimation(OpacityProperty, new DoubleAnimation(0.8, 0, Life));

        // The blob: swells with a gradient of the merged colours, then melts away.
        var gradient = new RadialGradientBrush(colors[0], colors[^1]) { GradientOrigin = new Point(0.35, 0.3) };
        var blob = new Ellipse { Width = 1, Height = 1, Fill = gradient };
        Place(blob, center, center);
        var swell = new DoubleAnimationUsingKeyFrames { Duration = Life };
        swell.KeyFrames.Add(new EasingDoubleKeyFrame(64, KeyTime.FromPercent(0.28), new BackEase { Amplitude = 0.6, EasingMode = EasingMode.EaseOut }));
        swell.KeyFrames.Add(new EasingDoubleKeyFrame(10, KeyTime.FromPercent(1), new CubicEase { EasingMode = EasingMode.EaseIn }));
        blob.BeginAnimation(WidthProperty, swell);
        blob.BeginAnimation(HeightProperty, swell);
        blob.BeginAnimation(Canvas.LeftProperty, Centred(swell, center));
        blob.BeginAnimation(Canvas.TopProperty, Centred(swell, center));
        var melt = new DoubleAnimationUsingKeyFrames { Duration = Life };
        melt.KeyFrames.Add(new LinearDoubleKeyFrame(0.95, KeyTime.FromPercent(0.3)));
        melt.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
        blob.BeginAnimation(OpacityProperty, melt);

        // The droplets: fly out in every direction, fall a little, shrink and fade.
        var count = 14;
        for (var i = 0; i < count; i++)
        {
            var angle = (i + random.NextDouble() * 0.6) / count * 2 * Math.PI;
            var distance = 70 + random.NextDouble() * 70;
            var radius = 3 + random.NextDouble() * 6;
            var drop = new Ellipse { Width = radius * 2, Height = radius * 2, Fill = new SolidColorBrush(colors[i % colors.Count]) };
            var move = new TranslateTransform();
            var shrink = new ScaleTransform(1, 1, radius, radius);
            drop.RenderTransform = new TransformGroup { Children = { shrink, move } };
            Place(drop, center - radius, center - radius, centred: false);
            var duration = new Duration(TimeSpan.FromMilliseconds(420 + random.Next(200)));
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, Math.Cos(angle) * distance, duration) { EasingFunction = easeOut });
            // Gravity: up and out first, then a short fall.
            var fall = new DoubleAnimationUsingKeyFrames { Duration = duration };
            fall.KeyFrames.Add(new EasingDoubleKeyFrame(Math.Sin(angle) * distance * 0.85, KeyTime.FromPercent(0.7), easeOut));
            fall.KeyFrames.Add(new EasingDoubleKeyFrame(Math.Sin(angle) * distance * 0.85 + 18, KeyTime.FromPercent(1), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            move.BeginAnimation(TranslateTransform.YProperty, fall);
            shrink.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.2, duration));
            shrink.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.2, duration));
            drop.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, duration) { BeginTime = TimeSpan.FromMilliseconds(120) });
        }

        var close = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        close.Tick += (_, _) =>
        {
            close.Stop();
            Close();
        };
        close.Start();
    }

    private void Place(FrameworkElement element, double left, double top, bool centred = true)
    {
        Canvas.SetLeft(element, centred ? left - element.Width / 2 : left);
        Canvas.SetTop(element, centred ? top - element.Height / 2 : top);
        canvas.Children.Add(element);
    }

    /// <summary>Grows a circle from one diameter to another, keeping it centred.</summary>
    private static void Grow(Ellipse circle, double from, double to, Duration duration, IEasingFunction ease)
    {
        var size = new DoubleAnimation(from, to, duration) { EasingFunction = ease };
        circle.BeginAnimation(WidthProperty, size);
        circle.BeginAnimation(HeightProperty, size);
        var offset = new DoubleAnimation(Size / 2 - from / 2, Size / 2 - to / 2, duration) { EasingFunction = ease };
        circle.BeginAnimation(Canvas.LeftProperty, offset);
        circle.BeginAnimation(Canvas.TopProperty, offset);
    }

    /// <summary>Keeps a circle centred while its diameter follows <paramref name="size"/>.</summary>
    private static DoubleAnimationUsingKeyFrames Centred(DoubleAnimationUsingKeyFrames size, double center)
    {
        var offset = new DoubleAnimationUsingKeyFrames { Duration = size.Duration };
        foreach (EasingDoubleKeyFrame key in size.KeyFrames)
            offset.KeyFrames.Add(new EasingDoubleKeyFrame(center - key.Value / 2, key.KeyTime, key.EasingFunction));
        return offset;
    }
}
