using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace QuotaRings.Widget;

/// <summary>Lifts windows to the very top for a moment (while a tray menu points at them) and puts each
/// back exactly where it was in the stacking order afterwards.</summary>
public sealed class ZOrder
{
    private const uint NoSize = 0x0001, NoMove = 0x0002, NoActivate = 0x0010;
    private const int GwHwndPrev = 3, GwlExStyle = -20, WsExTopmost = 0x0008;
    private static readonly IntPtr Topmost = new(-1), NotTopmost = new(-2);

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);

    private sealed record Saved(IntPtr Handle, IntPtr Above, bool WasTopmost);

    private readonly List<Saved> lifted = [];

    private static bool IsTopmost(IntPtr window) => (GetWindowLong(window, GwlExStyle) & WsExTopmost) != 0;

    /// <summary>Raises the window above everything, remembering where it was. Lifting it again does nothing.</summary>
    public void Lift(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !window.IsVisible || lifted.Any(s => s.Handle == handle)) return;
        var wasTopmost = IsTopmost(handle);
        // The nearest window above it in its own band (topmost or not) is where it goes back to.
        var above = GetWindow(handle, GwHwndPrev);
        while (above != IntPtr.Zero && IsTopmost(above) != wasTopmost) above = GetWindow(above, GwHwndPrev);
        lifted.Add(new Saved(handle, above, wasTopmost));
        SetWindowPos(handle, Topmost, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
    }

    /// <summary>Raises a window above the lifted ones, e.g. the menu pointing at them.</summary>
    public static void KeepOnTop(IntPtr handle)
    {
        if (handle != IntPtr.Zero) SetWindowPos(handle, Topmost, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
    }

    /// <summary>Puts every lifted window back, top one first, except <paramref name="keep"/>.</summary>
    public void Restore(Window? keep = null)
    {
        var kept = keep is null ? IntPtr.Zero : new WindowInteropHelper(keep).Handle;
        foreach (var saved in lifted)
        {
            if (saved.Handle == kept || !IsWindow(saved.Handle)) continue;
            if (saved.WasTopmost)
            {
                if (IsWindow(saved.Above)) SetWindowPos(saved.Handle, saved.Above, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
                continue;
            }
            SetWindowPos(saved.Handle, NotTopmost, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
            if (saved.Above != IntPtr.Zero && IsWindow(saved.Above) && !IsTopmost(saved.Above))
                SetWindowPos(saved.Handle, saved.Above, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
        }
        lifted.Clear();
    }
}
