using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace QuotaRings.Widget;

/// <summary>A ball cut apart: a bright blade stroke crosses it, the pieces slip along the cut, then glide
/// along the screen edge to where the new balls will sit and fade as those appear. It never takes clicks.</summary>
internal sealed class Slice : Window
{
    private static readonly TimeSpan Blade = TimeSpan.FromMilliseconds(130);
    private static readonly TimeSpan Slip = TimeSpan.FromMilliseconds(90);
    private static readonly TimeSpan Glide = TimeSpan.FromMilliseconds(340);
    private static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(130);
    private const double Tilt = 0.36; // the cut leans about 20 degrees

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);

    private readonly Canvas canvas = new();

    private Slice()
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

    /// <summary>Cuts <paramref name="picture"/> of a ball, shown at <paramref name="from"/> (pixels), into one
    /// piece per target centre (pixels). Pieces lined up one above the other are cut across; side by side,
    /// cut down. <paramref name="shown"/> runs once the overlay covers the ball, <paramref name="landed"/>
    /// once the pieces have arrived.</summary>
    public static void Play(BitmapSource picture, Native.RectPx from, IReadOnlyList<(int X, int Y)> targets,
                            Action shown, Action landed)
    {
        var radius = from.Width / 2;
        var pad = from.Width / 2;
        var left = Math.Min(from.Left, targets.Min(t => t.X - radius)) - pad;
        var top = Math.Min(from.Top, targets.Min(t => t.Y - radius)) - pad;
        var right = Math.Max(from.Right, targets.Max(t => t.X + radius)) + pad;
        var bottom = Math.Max(from.Bottom, targets.Max(t => t.Y + radius)) + pad;
        var slice = new Slice { Left = -32000, Top = -32000, Width = 1, Height = 1, Opacity = 0 };
        slice.Show();
        Native.Move(slice, left, top);
        slice.Dispatcher.BeginInvoke(() =>
        {
            var scale = VisualTreeHelper.GetDpi(slice).DpiScaleX;
            slice.Width = (right - left) / scale;
            slice.Height = (bottom - top) / scale;
            slice.UpdateLayout();
            Native.Move(slice, left, top);
            var vertical = targets.Count > 1 && Math.Abs(targets[^1].Y - targets[0].Y) >= Math.Abs(targets[^1].X - targets[0].X);
            slice.Build(picture, (from.Left - left) / scale, (from.Top - top) / scale, from.Width / scale,
                        targets.Select(t => ((t.X - left) / scale, (t.Y - top) / scale)).ToList(), vertical);
            slice.Opacity = 1;
            shown();
            After(Blade + Slip + Glide - TimeSpan.FromMilliseconds(50), landed);
            After(Blade + Slip + Glide + Fade + TimeSpan.FromMilliseconds(80), slice.Close);
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private static void After(TimeSpan delay, Action action)
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            action();
        };
        timer.Start();
    }

    /// <summary>Points on cut <paramref name="k"/>: across the ball when the pieces stack, else down it.</summary>
    private static (Point A, Point B) Cut(int k, int pieces, double size, bool across)
    {
        var at = size * k / pieces;
        var lean = size * Tilt / 2;
        return across
            ? (new Point(-size * 0.1, at - lean), new Point(size * 1.1, at + lean))
            : (new Point(at + lean, -size * 0.1), new Point(at - lean, size * 1.1));
    }

    private void Build(BitmapSource picture, double x, double y, double size,
                       IReadOnlyList<(double X, double Y)> targets, bool across)
    {
        var pieces = targets.Count;
        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var blade = new Duration(Blade);

        for (var i = 0; i < pieces; i++)
        {
            // The piece between cut i and cut i + 1 (or the ball's edge).
            var (a1, b1) = i == 0 ? (across ? (new Point(-size, -size), new Point(size * 2, -size)) : (new Point(-size, -size), new Point(-size, size * 2))) : Cut(i, pieces, size, across);
            var (a2, b2) = i == pieces - 1 ? (across ? (new Point(-size, size * 2), new Point(size * 2, size * 2)) : (new Point(size * 2, -size), new Point(size * 2, size * 2))) : Cut(i + 1, pieces, size, across);
            var outline = new PathFigure { StartPoint = a1, IsClosed = true };
            outline.Segments.Add(new LineSegment(b1, true));
            outline.Segments.Add(new LineSegment(b2, true));
            outline.Segments.Add(new LineSegment(a2, true));
            var piece = new Image { Source = picture, Width = size, Height = size, Clip = new PathGeometry([outline]) };
            Canvas.SetLeft(piece, x);
            Canvas.SetTop(piece, y);
            canvas.Children.Add(piece);

            // The piece's own middle, which ends on its target ball's centre.
            var middle = across ? new Point(size / 2, size * (i + 0.5) / pieces) : new Point(size * (i + 0.5) / pieces, size / 2);
            var spin = new RotateTransform(0, middle.X, middle.Y);
            var move = new TranslateTransform();
            piece.RenderTransform = new TransformGroup { Children = { spin, move } };
            var side = i - (pieces - 1) / 2.0;
            var (tx, ty) = targets[i];
            var dx = tx - (x + middle.X);
            var dy = ty - (y + middle.Y);
            // Slipping along the cut first, the way cut halves slide off each other.
            var slipX = across ? -side * 5 : side * 3;
            var slipY = across ? side * 3 : side * 5;

            Animate(move, TranslateTransform.XProperty, (slipX, Blade + Slip), (dx, Blade + Slip + Glide));
            Animate(move, TranslateTransform.YProperty, (slipY, Blade + Slip), (dy, Blade + Slip + Glide));
            Animate(spin, RotateTransform.AngleProperty, (side * 8, Blade + Slip), (0, Blade + Slip + Glide));
            piece.BeginAnimation(OpacityProperty, new DoubleAnimation(0, Fade) { BeginTime = Blade + Slip + Glide - TimeSpan.FromMilliseconds(40) });
        }

        // The blade: a bright line drawn along each cut, then gone.
        for (var k = 1; k < pieces; k++)
        {
            var (a, b) = Cut(k, pieces, size, across);
            var length = (b - a).Length;
            var line = new Line
            {
                X1 = x + a.X, Y1 = y + a.Y, X2 = x + b.X, Y2 = y + b.Y, Stroke = Brushes.White, StrokeThickness = 2.4,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeDashArray = [length / 2.4, length / 2.4], StrokeDashOffset = length / 2.4,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(0x9C, 0xC3, 0xFF), BlurRadius = 10, ShadowDepth = 0, Opacity = 1 },
            };
            canvas.Children.Add(line);
            line.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(length / 2.4, 0, blade) { EasingFunction = easeOut });
            var flash = new DoubleAnimationUsingKeyFrames { Duration = Blade + Slip + TimeSpan.FromMilliseconds(60) };
            flash.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(Blade)));
            flash.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(Blade + Slip + TimeSpan.FromMilliseconds(60))));
            line.BeginAnimation(OpacityProperty, flash);
        }
    }

    private static void Animate(Animatable target, DependencyProperty property, (double Value, TimeSpan At) first, (double Value, TimeSpan At) last)
    {
        var frames = new DoubleAnimationUsingKeyFrames { Duration = last.At };
        frames.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(Blade)));
        frames.KeyFrames.Add(new EasingDoubleKeyFrame(first.Value, KeyTime.FromTimeSpan(first.At), new CubicEase { EasingMode = EasingMode.EaseOut }));
        frames.KeyFrames.Add(new EasingDoubleKeyFrame(last.Value, KeyTime.FromTimeSpan(last.At), new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut }));
        target.BeginAnimation(property, frames);
    }
}
