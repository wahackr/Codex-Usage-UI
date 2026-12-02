using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace CodexUsageWidget;

// The min/max/close buttons are drawn by DWM, and WinUI 3's RequestedTheme
// never reaches them: an unpackaged app that forces Dark still gets light
// caption buttons. Worse, once mini mode rebuilds the frame, DWM keeps
// painting the caption-button block light no matter when or how often
// DWMWA_USE_IMMERSIVE_DARK_MODE is (re)set — PRs #26-#29 tried attribute
// re-assertion, caption-region re-registration, and SWP_FRAMECHANGED, and
// none forced the repaint. The fix is to remove the caption background DWM
// can stale-paint: with ExtendsContentIntoTitleBar the app draws its own
// dark title-bar area and the buttons float over it as transparent glyphs,
// so there is never a light strip to repaint. Their glyph colour still
// follows DWMWA_USE_IMMERSIVE_DARK_MODE (attribute 20; pre-2004 builds used
// 19), so we still flip it from the root element's resolved theme.
public sealed partial class MainWindow
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20 = 19;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    // Called after every ApplyTheme() (ActualTheme may have flipped) and after
    // SetBorderAndTitleBar rebuilds the frame on expand. Harmless in mini mode,
    // where the window is borderless and has no caption buttons.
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
}
