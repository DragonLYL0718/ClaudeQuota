using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuotaRings.Core;
using QuotaRings.UI;

namespace QuotaRings.Widget;

/// <summary><c>QuotaRings.exe --render-previews &lt;folder&gt;</c>: renders every size and account count,
/// in both languages and themes, from sample data, without reading saved accounts.</summary>
public static class Previews
{
    public static void Render(string folder)
    {
        Directory.CreateDirectory(folder);
        var now = DateTimeOffset.Now;
        var samples = Samples.Accounts(now);
        foreach (var dark in new[] { false, true })
        foreach (var lang in new[] { AppLanguage.Zh, AppLanguage.En })
        foreach (var size in new[] { WidgetSize.Small, WidgetSize.Medium, WidgetSize.Large })
        foreach (var count in new[] { 1, 2, 3, 4, 6, 7 })
        {
            var accounts = samples.Concat(samples.Select(s => s with { Id = s.Id + "b", Name = s.Name + " 2" })).Take(count).ToList();
            var palette = new Palette(dark, lang);
            // As in ball mode, the default: each account in its ball colour.
            var renderer = new WidgetRenderer(new RenderContext(palette, now, ShowSeconds: count % 2 == 0, IsRefreshing: count == 3)
            {
                AccountColors = accounts.Select((a, i) => (a.Id, palette.AccountColor(i))).ToDictionary(p => p.Id, p => p.Item2),
            });
            var pages = Display.Pages(accounts, WidgetRenderer.Capacity(size));
            var content = renderer.Build(size, pages[0], 0, pages.Count, pages.Select(p => p.Max(a => a.PeakPercent)).ToList(), () => { });
            Save(Card(content, size, palette), Path.Combine(folder, $"{size}-{count}-{(lang == AppLanguage.Zh ? "zh" : "en")}-{(dark ? "dark" : "light")}.png"));
        }
        foreach (var dark in new[] { false, true })
        foreach (var count in new[] { 1, 2, 4 })
        {
            var palette = new Palette(dark, AppLanguage.Zh);
            var rings = samples.Where(a => a.ShowsNumbers()).Take(count)
                .Select((a, i) => (a.DisplayWindows().Max(w => w.Percent), palette.AccountColor(i))).ToList();
            foreach (var half in new[] { false, true })
            {
                var view = new BallView { Width = BallWindow.Diameter, Height = BallWindow.Diameter, Half = half ? DockEdge.Right : null };
                view.Update(palette, rings);
                var canvas = new Canvas { Width = half ? BallWindow.Diameter / 2 : BallWindow.Diameter, Height = BallWindow.Diameter, ClipToBounds = true };
                canvas.Children.Add(view);
                var holder = new Border { Width = 70, Height = 70, Background = dark ? Brushes.DimGray : Brushes.LightGray, Child = canvas, UseLayoutRounding = true };
                Save(holder, Path.Combine(folder, $"Ball-{count}-{(half ? "half" : "whole")}-{(dark ? "dark" : "light")}.png"));
            }
        }
        foreach (var dark in new[] { false, true })
        {
            // A widget as the tray's widget menus show it: greyed, with its number on top.
            var palette = new Palette(dark, AppLanguage.Zh);
            var renderer = new WidgetRenderer(new RenderContext(palette, now, true, false));
            var two = samples.Take(2).ToList();
            var grid = new Grid { Width = WidgetRenderer.SizeOf(WidgetSize.Medium).Width, Height = WidgetRenderer.SizeOf(WidgetSize.Medium).Height };
            grid.Children.Add(Card(renderer.Build(WidgetSize.Medium, two, 0, 1, [two.Max(a => a.PeakPercent)], () => { }), WidgetSize.Medium, palette));
            grid.Children.Add(new Border { Background = Highlight.Veil, BorderBrush = Highlight.VeilEdge, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(18) });
            var badge = Highlight.Badge(48);
            Highlight.SetNumber(badge, 2);
            grid.Children.Add(badge);
            Save(grid, Path.Combine(folder, $"Numbered-{(dark ? "dark" : "light")}.png"));
        }
        RenderTrayMenu(Path.Combine(folder, "TrayMenu.png"));
        foreach (var dark in new[] { false, true })
        {
            // A widget showing a single AI: the ball is that account's own, both windows in its colour.
            var palette = new Palette(dark, AppLanguage.Zh);
            var one = samples.Take(1).ToList();
            var rings = WidgetWindow.BallRings(one, new Dictionary<string, Color> { [one[0].Id] = palette.AccountColor(0) });
            foreach (var half in new[] { false, true })
            {
                var view = new BallView { Width = BallWindow.Diameter, Height = BallWindow.Diameter, Half = half ? DockEdge.Right : null };
                view.Update(palette, rings);
                var canvas = new Canvas { Width = half ? BallWindow.Diameter / 2 : BallWindow.Diameter, Height = BallWindow.Diameter, ClipToBounds = true };
                canvas.Children.Add(view);
                Save(new Border { Width = 70, Height = 70, Background = dark ? Brushes.DimGray : Brushes.LightGray, Child = canvas },
                     Path.Combine(folder, $"BallSingle-{(half ? "half" : "whole")}-{(dark ? "dark" : "light")}.png"));
            }
        }
        var empty = new Palette(false, AppLanguage.Zh);
        Save(Card(new WidgetRenderer(new RenderContext(empty, now, true, false)).Empty(false), WidgetSize.Small, empty), Path.Combine(folder, "Small-0-zh-light.png"));
    }

    /// <summary>The tray menu as it looks with sample entries.</summary>
    private static void RenderTrayMenu(string path)
    {
        using var menu = new System.Windows.Forms.ContextMenuStrip();
        QuotaRings.UI.DarkMenuRenderer.Apply(menu);
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem("Claude") { Enabled = false });
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem("    Claude：5 小时 34% · 本周 9%") { Enabled = false });
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem("3 分钟前更新") { Enabled = false });
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem("立即刷新"));
        var show = new System.Windows.Forms.ToolStripMenuItem("显示小组件");
        menu.Items.Add(show);
        var add = new System.Windows.Forms.ToolStripMenuItem("新建小组件（2/3）");
        add.DropDownItems.Add("小");
        menu.Items.Add(add);
        var limit = new System.Windows.Forms.ToolStripMenuItem("最多小组件数量");
        limit.DropDownItems.Add("1 个");
        menu.Items.Add(limit);
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem("设置…"));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(new System.Windows.Forms.ToolStripMenuItem("退出额度环"));
        show.Select();
        var size = menu.GetPreferredSize(System.Drawing.Size.Empty);
        menu.Size = size;
        using var bitmap = new System.Drawing.Bitmap(size.Width, size.Height);
        menu.DrawToBitmap(bitmap, new System.Drawing.Rectangle(System.Drawing.Point.Empty, size));
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static Border Card(UIElement content, WidgetSize size, Palette palette)
    {
        var dimensions = WidgetRenderer.SizeOf(size);
        return new Border
        {
            Width = dimensions.Width, Height = dimensions.Height, CornerRadius = new CornerRadius(18),
            Padding = new Thickness(14, 12, 14, 12), Background = palette.Background, BorderBrush = palette.Border,
            BorderThickness = new Thickness(1), Child = content, UseLayoutRounding = true,
        };
    }

    private static void Save(FrameworkElement element, string path)
    {
        const double scale = 2;
        element.Measure(new Size(element.Width, element.Height));
        element.Arrange(new Rect(0, 0, element.Width, element.Height));
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)(element.Width * scale), (int)(element.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
