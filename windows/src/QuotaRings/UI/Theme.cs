using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using QuotaRings.Core;

namespace QuotaRings.UI;

public static class Theme
{
    /// <summary>Windows "app mode": dark unless apps are set to light.</summary>
    public static bool IsDark
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
            }
            catch (Exception) { return false; }
        }
    }

    public static readonly FontFamily Font = new("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
    public static readonly FontFamily Icons = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public static SolidColorBrush Brush(uint rgb, double opacity = 1)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(opacity * 255), (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }
}

/// <summary>Segoe Fluent Icons glyphs standing in for the macOS symbols.</summary>
public static class Glyph
{
    public const string Check = "";
    public const string Person = "";
    public const string Warning = "";
    public const string Clock = "";
    public const string Question = "";
    public const string Critical = "";
    public const string Bolt = "";
    public const string Hourglass = "";
    public const string Refresh = "";
    public const string More = "";
    public const string Gauge = "";
    public const string Grip = "";

    public static string For(AccountDisplayState state) => state switch
    {
        AccountDisplayState.Current => Check,
        AccountDisplayState.NeedsLogin => Person,
        AccountDisplayState.Error => Warning,
        AccountDisplayState.Stale => Clock,
        _ => Question,
    };

    public static string For(PaceKind kind) => kind switch
    {
        PaceKind.Normal => Check,
        PaceKind.Fast => Bolt,
        PaceKind.Exhausted => Hourglass,
        _ => Question,
    };
}

/// <summary>Colours and language for one render: blue below 70%, orange from 70%, red from 90%.
/// The ≥90% state is also marked with bold text and an icon.</summary>
public sealed class Palette(bool dark, AppLanguage lang)
{
    public bool Dark { get; } = dark;
    public AppLanguage Lang { get; } = lang;

    public Brush Fill(double percent) => percent >= 90 ? Theme.Brush(Dark ? 0xFF6961u : 0xD70015u)
        : percent >= 70 ? Theme.Brush(Dark ? 0xFFB340u : 0xB86200u)
        : Theme.Brush(Dark ? 0x4DA3FFu : 0x0071E3u);

    public Brush FillFaded(double percent) => Faded(Fill(percent), 0.6);

    public Brush Text(double percent) => percent >= 90 ? Theme.Brush(Dark ? 0xFF6961u : 0xD70015u)
        : percent >= 70 ? Theme.Brush(Dark ? 0xFFB340u : 0x8F4F00u)
        : Primary;

    public FontWeight Weight(double percent) => percent >= 90 ? FontWeights.Bold : FontWeights.SemiBold;

    public Brush Primary => Theme.Brush(Dark ? 0xF2F2F7u : 0x1D1D1Fu);
    public Brush Secondary => Theme.Brush(Dark ? 0x9A9AA1u : 0x6E6E73u);
    public Brush Track => Theme.Brush(Dark ? 0xFFFFFFu : 0x000000u, 0.12);
    public Brush Subtle => Theme.Brush(Dark ? 0xFFFFFFu : 0x000000u, 0.08);
    public Brush Divider => Theme.Brush(Dark ? 0xFFFFFFu : 0x000000u, 0.1);
    public Brush Background => Theme.Brush(Dark ? 0x242427u : 0xF7F7F9u);
    public Brush Border => Theme.Brush(Dark ? 0xFFFFFFu : 0x000000u, Dark ? 0.12 : 0.08);

    public string Name(UsageWindow window) => window.WindowLabel(Lang);

    private static readonly uint[] AccountLight = [0xE8803A, 0x1FA89B, 0x2D7FF0, 0xC04FD9, 0x6FA31F, 0xD9A400, 0x7B5CE0, 0xE0566B];
    private static readonly uint[] AccountDark = [0xF2994A, 0x2EC4B6, 0x4DA3FF, 0xE070F5, 0x8BC34A, 0xF5C518, 0x9D85F2, 0xFF6B7F];

    /// <summary>The colour that tells an account's ring apart on the floating ball, by its place in Settings.</summary>
    public Color AccountColor(int index)
    {
        var rgb = (Dark ? AccountDark : AccountLight)[((index % AccountLight.Length) + AccountLight.Length) % AccountLight.Length];
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }
    public string AppName => Lang.Pick("额度环", "Quota Rings");

    private static Brush Faded(Brush brush, double opacity)
    {
        var color = ((SolidColorBrush)brush).Color;
        return Theme.Brush((uint)(color.R << 16 | color.G << 8 | color.B), opacity);
    }
}

/// <summary>Outer ring: the shorter window. Inner ring: the longer one, when the service has it.</summary>
public sealed class DualRing : FrameworkElement
{
    public double Outer { get; init; }
    public double? Inner { get; init; }
    public double LineWidth { get; init; } = 8;
    public required Palette Palette { get; init; }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= LineWidth * 2) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var radius = (size - LineWidth) / 2;
        DrawRing(dc, center, radius, Outer, Palette.Fill(Outer));
        if (Inner is { } inner)
        {
            var innerRadius = radius - LineWidth - 2;
            if (innerRadius > LineWidth / 2) DrawRing(dc, center, innerRadius, inner, Palette.FillFaded(inner));
        }
    }

    private void DrawRing(DrawingContext dc, Point center, double radius, double percent, Brush color)
    {
        dc.DrawEllipse(null, new Pen(Palette.Track, LineWidth), center, radius, radius);
        if (!(percent > 0)) return;
        var fraction = Math.Clamp(percent / 100, 0.001, 1);
        var pen = new Pen(color, LineWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (fraction >= 0.9999)
        {
            dc.DrawEllipse(null, pen, center, radius, radius);
            return;
        }
        var angle = fraction * 2 * Math.PI;
        var start = new Point(center.X, center.Y - radius);
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(start, false, false);
            context.ArcTo(end, new Size(radius, radius), 0, fraction > 0.5, SweepDirection.Clockwise, true, true);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }
}

/// <summary>A horizontal stack with gaps, like SwiftUI's HStack/VStack spacing.</summary>
public sealed class Stack : Panel
{
    public Orientation Orientation { get; init; } = Orientation.Vertical;
    public double Spacing { get; init; }

    protected override Size MeasureOverride(Size available)
    {
        double main = 0, cross = 0;
        var visible = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(Orientation == Orientation.Horizontal
                ? new Size(double.PositiveInfinity, available.Height)
                : new Size(available.Width, double.PositiveInfinity));
            if (child.Visibility == Visibility.Collapsed) continue;
            visible++;
            var desired = child.DesiredSize;
            main += Orientation == Orientation.Horizontal ? desired.Width : desired.Height;
            cross = Math.Max(cross, Orientation == Orientation.Horizontal ? desired.Height : desired.Width);
        }
        main += Math.Max(0, visible - 1) * Spacing;
        return Orientation == Orientation.Horizontal ? new Size(main, cross) : new Size(cross, main);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double offset = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var desired = child.DesiredSize;
            if (Orientation == Orientation.Horizontal)
            {
                child.Arrange(new Rect(offset, 0, desired.Width, final.Height));
                offset += desired.Width + Spacing;
            }
            else
            {
                child.Arrange(new Rect(0, offset, final.Width, desired.Height));
                offset += desired.Height + Spacing;
            }
        }
        return final;
    }
}
