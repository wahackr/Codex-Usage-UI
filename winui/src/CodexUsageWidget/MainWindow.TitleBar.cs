using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace CodexUsageWidget;

// The min/max/close caption is drawn by DWM, and WinUI 3's RequestedTheme
// never reaches it: an unpackaged app that forces Dark still gets the light
// caption strip. The documented switch is DWMWA_USE_IMMERSIVE_DARK_MODE
// (attribute 20; the pre-2004 builds used 19), so we flip it ourselves from
// the root element's resolved theme.
public sealed partial class MainWindow
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20 = 19;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpNoActivate = 0x0010;

    // Called after every ApplyTheme() (ActualTheme may have flipped) and after
    // SetBorderAndTitleBar(true, ...) rebuilds the caption on expand. Harmless
    // in mini mode, where the window is borderless and has no caption.
    private void ApplyTitleBarTheme()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero) return;
        var dark = Root.ActualTheme == ElementTheme.Dark ? 1 : 0;
        if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
        {
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20, ref dark, sizeof(int));
        }
    }

    // Setting the attribute does not repaint a caption that already exists:
    // expanding from mini mode rebuilds the frame and DWM keeps painting the
    // stale light strip until something forces a non-client redraw. Toggling
    // the caption region through InputNonClientPointerSource is the documented
    // trigger, so re-register it (or clear it in mini mode) right after the
    // attribute lands. The rect mirrors UpdateDragRegion()'s expanded-mode
    // default: the whole client area minus the icon-button row, which WinUI
    // paints as the caption anyway — exact bounds do not matter for the
    // invalidation, and AppWindow (SDK 1.7) exposes no frame rect to measure.
    private void RepaintTitleBar()
    {
        var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        if (_miniMode)
        {
            source.ClearRegionRects(NonClientRegionKind.Caption);
            return;
        }
        var client = AppWindow.ClientSize;
        source.SetRegionRects(NonClientRegionKind.Caption,
            new[] { new RectInt32(0, 0, Math.Max(1, client.Width), Math.Max(1, client.Height - 46)) });
    }

    // SetBorderAndTitleBar(true) and ResizeClient rebuild the non-client area,
    // but neither forces DWM to repaint the caption it creates: the fresh
    // caption initialises with the default light buttons and keeps painting
    // them even though the dark-mode attribute is set (PR #27's inline nudge
    // and a later dispatcher-turn nudge both proved insufficient). The
    // definitive trigger is SetWindowPos with SWP_FRAMECHANGED: it forces DWM
    // to recalculate and repaint the non-client area synchronously, so set
    // the attribute first, then frame-change, then re-assert and nudge once
    // more against the now-current caption.
    private void RepaintTitleBarAfterFrameChange()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == IntPtr.Zero) return;
        ApplyTitleBarTheme();
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SwpNoMove | SwpNoSize | SwpFrameChanged | SwpNoActivate);
        ApplyTitleBarTheme();
        RepaintTitleBar();
    }

#if DEBUG
    // Temporary diagnostic: run the app from a terminal and print the DWM
    // dark-mode attribute state plus force a repaint, to pin down whether the
    // light caption after expand is an attribute problem or a repaint problem.
    protected override void OnKeyDown(Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Windows.System.VirtualKey.T) return;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        int value = 0;
        int hr = DwmGetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, out value, sizeof(int));
        System.Diagnostics.Debug.WriteLine(
            $"[titlebar] hwnd=0x{hwnd:X} darkAttr={value} getHr=0x{hr:X8} " +
            $"actualTheme={Root.ActualTheme} mini={_miniMode}");
        RepaintTitleBarAfterFrameChange();
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
#endif
}
