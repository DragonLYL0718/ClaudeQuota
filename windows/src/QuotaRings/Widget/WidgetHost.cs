using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using QuotaRings.Core;
using Drawing = System.Drawing;

namespace QuotaRings.Widget;

/// <summary>The owner of every widget window. Owned windows don't get Alt+Tab entries of their own, so all
/// widgets share this window's one entry. Its taskbar button is taken off again once it is shown, so the
/// taskbar doesn't mark the app as an open window. Choosing it brings every widget to the front, like Show Widgets; switching away lets
/// the ones that aren't always on top sink back, while the always-on-top ones and the balls stay on top.
/// It stands beyond every screen, where nobody sees it, and gives Windows its own thumbnail: a normal-sized
/// light blue card with the app icon, so its Alt+Tab entry matches the others. (WPF draws nothing for a
/// window that is off every screen, so a live thumbnail would be blank.)</summary>
public sealed class WidgetHost : Window
{
    private const int CardWidth = 480, CardHeight = 300;
    private const int WmDwmSendIconicThumbnail = 0x0323, WmDwmSendIconicLivePreviewBitmap = 0x0326;
    private const int DwmwaForceIconicRepresentation = 7, DwmwaHasIconicBitmap = 10;

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmSetIconicThumbnail(IntPtr window, IntPtr bitmap, int flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetIconicLivePreviewBitmap(IntPtr window, IntPtr bitmap, IntPtr offset, int flags);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);

    [ComImport, Guid("56FDF342-FD6D-11d0-958A-006097C9A090"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(IntPtr window);
        void DeleteTab(IntPtr window);
        void ActivateTab(IntPtr window);
        void SetActiveAlt(IntPtr window);
    }
    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")] private class TaskbarList;

    /// <summary>Sent to every top-level window when Explorer (and with it the taskbar) restarts.</summary>
    private static readonly int WmTaskbarCreated = RegisterWindowMessage("TaskbarCreated");
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);

    /// <summary>Takes the window's button off the taskbar, so a pinned Quota Rings doesn't look like an open
    /// window. Its Alt+Tab entry stays: Alt+Tab lists the window by its style, not by the button.</summary>
    private void RemoveTaskbarButton()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        try
        {
            var list = (ITaskbarList)new TaskbarList();
            list.HrInit();
            list.DeleteTab(handle);
            Marshal.ReleaseComObject(list);
        }
        catch (COMException) { }
    }

    private const int WmActivate = 0x0006, GaRoot = 2, VkMenu = 0x12;
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, int flags);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int max);

    /// <summary>The taskbars, their thumbnails and overflow, Alt+Tab and Task View.</summary>
    private static readonly HashSet<string> ShellWindows =
    [
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "TaskListThumbnailWnd", "TopLevelWindowForOverflowXamlIsland",
        "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "ForegroundStaging",
    ];

    private static string ClassOf(IntPtr window)
    {
        if (window == IntPtr.Zero) return "";
        var name = new System.Text.StringBuilder(256);
        return GetClassName(window, name, name.Capacity) > 0 ? name.ToString() : "";
    }

    /// <summary>The host was chosen in Alt+Tab, Task View or on the taskbar (not merely given the focus by
    /// Windows).</summary>
    public event Action? Summoned;

    /// <summary>Closing it from the taskbar, Alt+Tab or Alt+F4 would close every widget it owns, so that only
    /// brings the widgets up. Quitting the app still closes it (a closing app ignores the cancel).</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = true;
        Summoned?.Invoke();
    }

    public WidgetHost()
    {
        Title = Lang.Tr("额度环", "Quota Rings");
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico"));
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = true;
        Width = CardWidth;
        Height = CardHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        // Beyond the left of every screen.
        Left = SystemParameters.VirtualScreenLeft - CardWidth - 200;
        Top = SystemParameters.VirtualScreenTop;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            var on = 1;
            DwmSetWindowAttribute(handle, DwmwaForceIconicRepresentation, ref on, sizeof(int));
            DwmSetWindowAttribute(handle, DwmwaHasIconicBitmap, ref on, sizeof(int));
            HwndSource.FromHwnd(handle)?.AddHook(OnMessage);
        };
        Loaded += (_, _) => Dispatcher.BeginInvoke(RemoveTaskbarButton, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        // Minimizing an owner hides every window it owns; the widgets must never go with it.
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        };
    }

    /// <summary>Windows asks for the thumbnail (Alt+Tab, taskbar) and the full-size preview as needed.</summary>
    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmTaskbarCreated)
            Dispatcher.BeginInvoke(RemoveTaskbarButton, System.Windows.Threading.DispatcherPriority.Background);
        else if (message == WmActivate &&(wParam.ToInt64() & 0xFFFF) != 0)
        {
            // Windows also hands the focus to this window by itself, e.g. when another window closes or
            // minimizes and this one is next in line. Only a choice made in Alt+Tab, Task View or on the taskbar
            // brings the widgets up; otherwise a docked ball would open into a window out of nowhere.
            var before = ClassOf(GetAncestor(lParam, GaRoot));
            GetCursorPos(out var cursor);
            var under = ClassOf(GetAncestor(WindowFromPoint(cursor), GaRoot));
            var alt = (GetAsyncKeyState(VkMenu) & 0x8000) != 0;
            var chosen = alt || ShellWindows.Contains(before) || ShellWindows.Contains(under);
            Journal.Log(null, $"host activated: previous '{before}', under cursor '{under}', alt={alt} -> "
                + (chosen ? "chosen by the user, show widgets" : "handed over by Windows, ignored"));
            if (chosen) Summoned?.Invoke();
        }
        else if (message == WmDwmSendIconicThumbnail)
        {
            // The largest size allowed: width in the high word, height in the low word.
            var maxWidth = (int)((lParam.ToInt64() >> 16) & 0xFFFF);
            var maxHeight = (int)(lParam.ToInt64() & 0xFFFF);
            var scale = Math.Min((double)maxWidth / CardWidth, (double)maxHeight / CardHeight);
            Send(window, (int)(CardWidth * scale), (int)(CardHeight * scale), thumbnail: true);
            handled = true;
        }
        else if (message == WmDwmSendIconicLivePreviewBitmap)
        {
            Send(window, CardWidth, CardHeight, thumbnail: false);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private static void Send(IntPtr window, int width, int height, bool thumbnail)
    {
        if (width < 1 || height < 1) return;
        using var picture = Draw(width, height);
        var bitmap = picture.GetHbitmap(Drawing.Color.FromArgb(0, 0, 0, 0));
        try
        {
            if (thumbnail) DwmSetIconicThumbnail(window, bitmap, 0);
            else DwmSetIconicLivePreviewBitmap(window, bitmap, IntPtr.Zero, 0);
        }
        finally { DeleteObject(bitmap); }
    }

    /// <summary>A light blue card with the app icon in the middle.</summary>
    private static Drawing.Bitmap Draw(int width, int height)
    {
        var picture = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Drawing.Graphics.FromImage(picture);
        g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        using (var ground = new Drawing.Drawing2D.LinearGradientBrush(new Drawing.Rectangle(0, 0, width, height),
                   Drawing.Color.FromArgb(0xDC, 0xEB, 0xFF), Drawing.Color.FromArgb(0xB9, 0xD6, 0xFF), 90f))
            g.FillRectangle(ground, 0, 0, width, height);
        var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))!.Stream;
        var side = (int)(Math.Min(width, height) * 0.45);
        using var icon = new Drawing.Icon(stream, 256, 256);
        using var image = icon.ToBitmap();
        g.DrawImage(image, (width - side) / 2, (height - side) / 2, side, side);
        return picture;
    }
}
