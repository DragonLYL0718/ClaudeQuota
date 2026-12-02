using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace QuotaRings.UI;

/// <summary>The tray menu in the same look as Quota Rings' notification cards: a dark rounded panel, light
/// text, and a rounded blue highlight.</summary>
public sealed class DarkMenuRenderer : Forms.ToolStripRenderer
{
    public static readonly Color Panel = Color.FromArgb(0x20, 0x20, 0x20);
    public static readonly Color Edge = Color.FromArgb(0x3A, 0x3A, 0x3A);
    public static readonly Color Text = Color.FromArgb(0xF2, 0xF2, 0xF2);
    public static readonly Color Muted = Color.FromArgb(0x9A, 0x9A, 0xA1);
    public static readonly Color Accent = Color.FromArgb(0x2F, 0x6F, 0xEB);
    public static readonly Color Line = Color.FromArgb(0x33, 0x33, 0x33);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    /// <summary>Styles a menu and every submenu it opens: renderer, font, padding and Windows 11 round corners.</summary>
    public static void Apply(Forms.ToolStripDropDown menu)
    {
        menu.Renderer = new DarkMenuRenderer();
        menu.Font = new Font("Microsoft YaHei UI", 9.5f);
        menu.BackColor = Panel;
        menu.ForeColor = Text;
        menu.Padding = new Forms.Padding(4, 6, 4, 6);
        menu.Opened += (_, _) => RoundCorners(menu.Handle);
        menu.ItemAdded += (_, e) => Style(e.Item);
        foreach (Forms.ToolStripItem item in menu.Items) Style(item);
    }

    private static void Style(Forms.ToolStripItem item)
    {
        item.ForeColor = Text;
        item.Padding = new Forms.Padding(item.Padding.Left, 3, item.Padding.Right, 3);
        if (item is Forms.ToolStripMenuItem { DropDown: Forms.ToolStripDropDownMenu dropDown } && dropDown.Renderer is not DarkMenuRenderer)
            Apply(dropDown);
    }

    private static void RoundCorners(IntPtr handle)
    {
        // DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2. Ignored before Windows 11.
        var round = 2;
        try { DwmSetWindowAttribute(handle, 33, ref round, sizeof(int)); }
        catch (DllNotFoundException) { }
    }

    protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(Panel);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Edge);
        var bounds = e.AffectedBounds;
        e.Graphics.DrawRectangle(pen, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
    }

    protected override void OnRenderImageMargin(Forms.ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(Panel);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        var bounds = new Rectangle(2, 1, e.Item.Width - 4, e.Item.Height - 2);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Rounded(bounds, 6);
        using var brush = new SolidBrush(Accent);
        e.Graphics.FillPath(brush, path);
    }

    protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = !e.Item.Enabled ? Muted : Text;
        e.TextFont = e.Item.Font;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(Forms.ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Enabled == false ? Muted : Text;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
    {
        // A check mark in the accent colour, without the default box.
        var bounds = e.ImageRectangle;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(e.Item.Selected ? Text : Accent, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var x = bounds.X + bounds.Width / 2f;
        var y = bounds.Y + bounds.Height / 2f;
        e.Graphics.DrawLines(pen, [new PointF(x - 5, y), new PointF(x - 1.5f, y + 3.5f), new PointF(x + 5, y - 4)]);
    }

    protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Line);
        var y = e.Item.Height / 2;
        e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
    }

    private static GraphicsPath Rounded(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
