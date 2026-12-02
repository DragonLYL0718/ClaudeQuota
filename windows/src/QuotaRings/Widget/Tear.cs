using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace QuotaRings.Widget;

/// <summary>A widget torn apart like paper: its picture splits left from right along ragged lines into strips,
/// which part sideways, tilt, and fly to where the new widgets will stand, one above the other, then fade as
/// those appear. It never takes clicks.</summary>
internal sealed class Tear : Window
{
    private static readonly TimeSpan Rip = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan Fly = TimeSpan.FromMilliseconds(360);
    private static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(140);

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);

    private readonly Canvas canvas = new();

    private Tear()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;
        Content = canvas;
        SourceInitialized += (_, _) =>
        {
            // Click-through, and out of Alt+Tab.
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x20 | 0x80);
        };
    }

    /// <summary>Tears <paramref name="picture"/>, shown at <paramref name="from"/> (pixels), into one strip per
    /// target (top-left pixel positions of windows the same size). <paramref name="shown"/> runs once the
    /// overlay covers the original, <paramref name="landed"/> once the strips have arrived.</summary>
    public static void Play(BitmapSource picture, Native.RectPx from, IReadOnlyList<(int X, int Y)> targets,
                            Action shown, Action landed)
    {
        // The overlay covers the original and every target.
        var left = Math.Min(from.Left, targets.Min(t => t.X));
        var top = Math.Min(from.Top, targets.Min(t => t.Y));
        var right = Math.Max(from.Right, targets.Max(t => t.X + from.Width));
        var bottom = Math.Max(from.Bottom, targets.Max(t => t.Y + from.Height));
        var tear = new Tear { Left = -32000, Top = -32000, Width = 1, Height = 1, Opacity = 0 };
        tear.Show();
        Native.Move(tear, left, top);
        tear.Dispatcher.BeginInvoke(() =>
        {
            // Sized once on its monitor, whose scaling decides the units.
            var scale = VisualTreeHelper.GetDpi(tear).DpiScaleX;
            tear.Width = (right - left) / scale;
            tear.Height = (bottom - top) / scale;
            tear.UpdateLayout();
            Native.Move(tear, left, top);
            tear.Build(picture, (from.Left - left) / scale, (from.Top - top) / scale,
                       targets.Select(t => ((t.X - left) / scale, (t.Y - top) / scale)).ToList(), from.Width / scale, from.Height / scale);
            tear.Opacity = 1;
            shown();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = Rip + Fly - TimeSpan.FromMilliseconds(60) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                landed();
            };
            timer.Start();
            var close = new System.Windows.Threading.DispatcherTimer { Interval = Rip + Fly + Fade + TimeSpan.FromMilliseconds(80) };
            close.Tick += (_, _) =>
            {
                close.Stop();
                tear.Close();
            };
            close.Start();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void Build(BitmapSource picture, double x, double y, IReadOnlyList<(double X, double Y)> targets,
                       double width, double height)
    {
        var random = new Random();
        var pieces = targets.Count;
        // Shared ragged lines down the picture between neighbouring strips, so they fit before they part.
        var lines = new List<List<Point>>();
        for (var k = 1; k < pieces; k++)
        {
            var line = new List<Point>();
            var baseX = width * k / pieces;
            for (var py = 0.0; py < height; py += 7) line.Add(new Point(baseX + random.NextDouble() * 10 - 5, py));
            line.Add(new Point(baseX + random.NextDouble() * 10 - 5, height));
            lines.Add(line);
        }
        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        for (var i = 0; i < pieces; i++)
        {
            var leftEdge = i == 0 ? [new Point(0, 0), new Point(0, height)] : lines[i - 1];
            var rightEdge = i == pieces - 1 ? [new Point(width, 0), new Point(width, height)] : lines[i];
            var outline = new PathFigure { StartPoint = leftEdge[0], IsClosed = true };
            foreach (var point in leftEdge.Skip(1)) outline.Segments.Add(new LineSegment(point, true));
            foreach (var point in rightEdge.AsEnumerable().Reverse()) outline.Segments.Add(new LineSegment(point, true));
            var clip = new PathGeometry([outline]);

            var piece = new Canvas { Width = width, Height = height };
            piece.Children.Add(new Image { Source = picture, Width = width, Height = height, Clip = clip });
            // The torn edges, as light paper fibres.
            foreach (var edge in new[] { i > 0 ? lines[i - 1] : null, i < pieces - 1 ? lines[i] : null }.OfType<List<Point>>())
                piece.Children.Add(new Polyline
                {
                    Points = new PointCollection(edge), Stroke = new SolidColorBrush(Color.FromArgb(0xB0, 0xF4, 0xF1, 0xEA)),
                    StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round,
                    Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.5 },
                });
            Canvas.SetLeft(piece, x);
            Canvas.SetTop(piece, y);
            canvas.Children.Add(piece);

            // Torn left from right: the strips part sideways and tilt, then each flies until its middle sits on
            // its target window's middle, wherever that is (the new widgets stand one above the other).
            var middle = width * (i + 0.5) / pieces;
            var spin = new RotateTransform(0, middle, height / 2);
            var move = new TranslateTransform();
            piece.RenderTransform = new TransformGroup { Children = { spin, move } };
            var side = i - (pieces - 1) / 2.0;
            var (tx, ty) = targets[i];
            var dx = tx + width / 2 - (x + middle);
            var dy = ty - y;

            var moveX = new DoubleAnimationUsingKeyFrames { Duration = Rip + Fly };
            moveX.KeyFrames.Add(new EasingDoubleKeyFrame(side * 14, KeyTime.FromTimeSpan(Rip), easeOut));
            moveX.KeyFrames.Add(new EasingDoubleKeyFrame(dx, KeyTime.FromTimeSpan(Rip + Fly), new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut }));
            move.BeginAnimation(TranslateTransform.XProperty, moveX);
            var moveY = new DoubleAnimationUsingKeyFrames { Duration = Rip + Fly };
            moveY.KeyFrames.Add(new EasingDoubleKeyFrame(4, KeyTime.FromTimeSpan(Rip), easeOut));
            moveY.KeyFrames.Add(new EasingDoubleKeyFrame(dy, KeyTime.FromTimeSpan(Rip + Fly), new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut }));
            move.BeginAnimation(TranslateTransform.YProperty, moveY);
            var turn = new DoubleAnimationUsingKeyFrames { Duration = Rip + Fly };
            turn.KeyFrames.Add(new EasingDoubleKeyFrame(side * 6 + (random.NextDouble() - 0.5) * 2, KeyTime.FromTimeSpan(Rip), easeOut));
            turn.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(Rip + Fly), easeOut));
            spin.BeginAnimation(RotateTransform.AngleProperty, turn);
            piece.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Fade) { BeginTime = Rip + Fly - TimeSpan.FromMilliseconds(40) });
        }
    }
}
