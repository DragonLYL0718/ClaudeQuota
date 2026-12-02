using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace QuotaRings.UI;

/// <summary>An on/off switch like the one on a phone: a pill whose knob slides across and turns blue when on.</summary>
public sealed class ToggleSwitch : Border
{
    private static readonly Brush OnBrush = Theme.Brush(0x2F6FEB);
    private static readonly Brush OffBrush = Theme.Brush(0x808080, 0.45);
    private readonly TranslateTransform slide = new();

    public bool IsOn { get; private set; }

    public ToggleSwitch(bool on)
    {
        Width = 36;
        Height = 20;
        CornerRadius = new CornerRadius(10);
        Child = new Ellipse
        {
            Width = 14, Height = 14, Fill = Brushes.White, Margin = new Thickness(3, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = slide,
        };
        Set(on, animate: false);
    }

    public void Set(bool on, bool animate = true)
    {
        IsOn = on;
        Background = on ? OnBrush : OffBrush;
        var x = on ? 16 : 0;
        if (animate)
            slide.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(x, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else slide.X = x;
    }
}

/// <summary>Menu rows with their own controls, so the menu shows at a glance what is on and what is chosen.
/// The menu stays open while they are used.</summary>
public static class MenuRows
{
    private static readonly Brush Chosen = Theme.Brush(0x2F6FEB);
    private static readonly Brush Option = Theme.Brush(0x808080, 0.18);

    private static Grid Row(string label, string? note, UIElement control)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(new TextBlock { Text = label });
        if (note is not null)
            text.Children.Add(new TextBlock { Text = note, FontSize = 11, Opacity = 0.6 });
        var grid = new Grid { MinWidth = 260 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(text);
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    /// <summary>A label with an on/off switch; clicking anywhere on the row flips it.</summary>
    public static MenuItem Switch(string label, string? note, bool on, bool enabled, Action<bool> changed)
    {
        var toggle = new ToggleSwitch(on) { VerticalAlignment = VerticalAlignment.Center, Opacity = enabled ? 1 : 0.5 };
        var item = new MenuItem { Header = Row(label, note, toggle), StaysOpenOnClick = true, IsEnabled = enabled };
        item.Click += (_, _) =>
        {
            toggle.Set(!toggle.IsOn);
            changed(toggle.IsOn);
        };
        return item;
    }

    /// <summary>A label with a row of options, one of them chosen.</summary>
    public static MenuItem Segments(string label, IReadOnlyList<(string Text, bool Selected, Action Pick)> options)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var pills = new List<Border>();
        void Mark(Border chosen)
        {
            foreach (var pill in pills)
            {
                pill.Background = pill == chosen ? Chosen : Option;
                ((TextBlock)pill.Child).Foreground = pill == chosen ? Brushes.White : SystemColors.MenuTextBrush;
            }
        }
        foreach (var (text, selected, pick) in options)
        {
            var pill = new Border
            {
                CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 2, 9, 3), Margin = new Thickness(3, 0, 0, 0),
                Cursor = Cursors.Hand, Child = new TextBlock { Text = text, FontSize = 12 },
            };
            pill.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                Mark(pill);
                pick();
            };
            pills.Add(pill);
            bar.Children.Add(pill);
        }
        foreach (var (pill, option) in pills.Zip(options))
        {
            pill.Background = option.Selected ? Chosen : Option;
            if (option.Selected) ((TextBlock)pill.Child).Foreground = Brushes.White;
        }
        var item = new MenuItem { Header = Row(label, null, bar), StaysOpenOnClick = true };
        // Text in an unchosen pill takes the menu's own colour, whatever the theme.
        item.Loaded += (_, _) =>
        {
            foreach (var (pill, option) in pills.Zip(options))
                if (!option.Selected && pill.Background == Option) ((TextBlock)pill.Child).Foreground = item.Foreground;
        };
        return item;
    }
}
