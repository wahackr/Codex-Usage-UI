using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.Graphics;

namespace CodexUsageWidget;

// Mini mode: the same window shrunk to a 390x46 strip, like the Electron
// window recreated frameless with skipTaskbar. WinUI can resize and re-frame
// a live window, so no window is rebuilt here.
public sealed partial class MainWindow
{
    public const int MiniWidth = 390;
    public const int MiniHeight = 46;

    // The expand button plus its gap; kept out of the draggable caption
    // region so the button stays clickable.
    private const int StripButtonZone = 40;

    private bool _miniMode;

    public bool MiniMode
    {
        get => _miniMode;
        set => SetMiniMode(value);
    }

    public bool SetMiniMode(bool value)
    {
        _miniMode = value;
        _settings.SaveMiniMode(_miniMode);
        ApplyMode();
        _tray?.RefreshState();
        return _miniMode;
    }

    private void ApplyMode()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(!_miniMode, !_miniMode);
            // The height auto-fits the content (FitToContent), so manual resize
            // and maximize only let the user break that fit. Lock the size in
            // both modes; the window stays draggable via the caption region.
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
        }
        // The frame rebuild can reset the caption-button theme, so re-assert
        // the DWM dark-mode attribute; the buttons float over the app-drawn
        // title bar, so there is no caption background left to stale-paint.
        ApplyTitleBarTheme();
        AppWindow.IsShownInSwitchers = !_miniMode;
        FullView.Visibility = _miniMode ? Visibility.Collapsed : Visibility.Visible;
        Strip.Visibility = _miniMode ? Visibility.Visible : Visibility.Collapsed;
        // ToolTip is an attached property in WinUI, not a member of Button.
        ToolTipService.SetToolTip(MiniButton, _miniMode ? "Exit mini mode" : "Mini mode");
        AppWindow.ResizeClient(new SizeInt32(_miniMode ? MiniWidth : FullWidth, _miniMode ? MiniHeight : FullHeight));
        // Back from compact: snap the expanded window to the computed
        // section fit instead of leaving it at the launch box.
        if (!_miniMode) FitToContent();
        UpdateDragRegion();
    }

    // With the title bar drawn by the app in both modes, dragging is wired
    // through InputNonClientPointerSource: in mini mode the strip itself
    // (minus the expand button); in expanded mode the header band above the
    // content plus the part of the header row left of the icon buttons. The
    // floating min/max/close buttons sit above these regions and still win
    // their own hit-testing.
    private void UpdateDragRegion()
    {
        var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        source.ClearRegionRects(NonClientRegionKind.Caption);
        if (_miniMode)
        {
            var width = (int)Math.Max(0, Strip.ActualWidth - StripButtonZone);
            source.SetRegionRects(NonClientRegionKind.Caption, new[] { new RectInt32(0, 0, width, MiniHeight) });
            return;
        }
        // Before the first layout pass the header geometry is unknown; the
        // FullView.SizeChanged hook retries once the buttons have a size.
        if (Root.ActualWidth <= 0 || MiniButton.ActualWidth <= 0) return;
        var origin = MiniButton.TransformToVisual(Root).TransformPoint(new Point(0, 0));
        var band = (int)Math.Max(0, origin.Y);
        var left = (int)Math.Max(0, origin.X);
        var row = (int)Math.Max(0, MiniButton.ActualHeight);
        source.SetRegionRects(NonClientRegionKind.Caption, new[]
        {
            new RectInt32(0, 0, (int)Root.ActualWidth, band),
            new RectInt32(0, band, left, row),
        });
    }

    private void OnMiniClick(object sender, RoutedEventArgs e) => MiniMode = !_miniMode;

    private void OnExpandClick(object sender, RoutedEventArgs e) => MiniMode = false;
}
