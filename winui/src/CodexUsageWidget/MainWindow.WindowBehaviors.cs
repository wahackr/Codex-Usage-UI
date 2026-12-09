using CodexUsageWidget.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace CodexUsageWidget;

// The window-side settings the footer exposes: grow-to-fit content, always on
// top, and launch-at-login ΓÇö the ipcMain handlers at the bottom of main.cjs.
public sealed partial class MainWindow
{
    private readonly StartupTask _startup = new();
    private bool _fitting;

    private void AttachWindowBehaviors()
    {
        // The card section changes size when usage data swaps card
        // visibility, so the fit recomputes on every layout change there.
        CardsSection.SizeChanged += (_, _) =>
        {
            FitToContent();
            if (!_miniMode) UpdateDragRegion();
        };
        AlwaysOnTopToggle.IsChecked = IsAlwaysOnTop();
        OpenAtLoginToggle.IsChecked = _startup.IsEnabled();
    }

    // The window height is header + cards + footer, the three sections of
    // FullView. The header and footer are fixed once laid out; only the card
    // section varies with the account tier (one card on the free plan, up to
    // three on paid plans), so the fit measures just that part.
    private void FitToContent()
    {
        if (_miniMode || _fitting) return;
        _fitting = true;
        try
        {
            FullView.UpdateLayout();
            var header = HeaderSection.ActualHeight;
            var footer = FooterSection.ActualHeight;
            var cards = CardsSection.ActualHeight;
            if (header <= 0 || footer <= 0) return;

            // FullView's own padding (top clears the caption buttons, bottom
            // is breathing room) sits outside the three sections, plus the
            // expanded-mode cushion below the footer.
            var natural = header + cards + footer
                + FullView.Padding.Top + FullView.Padding.Bottom + ExpandedCushion;

            var client = AppWindow.ClientSize;
            var frameHeight = Math.Max(0, AppWindow.Size.Height - client.Height);
            var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            var available = Math.Max(0, workArea.Height - frameHeight);
            var fitted = (int)Math.Min(Math.Ceiling(natural), available);
            if (fitted != client.Height)
                AppWindow.ResizeClient(new SizeInt32(client.Width, fitted));
        }
        catch
        {
            // A display query can fail mid-unplug; the next refresh retries.
        }
        finally
        {
            _fitting = false;
        }
    }

    private void OnAlwaysOnTopClick(object sender, RoutedEventArgs e) => SetAlwaysOnTop(AlwaysOnTopToggle.IsChecked == true);

    // The checkbox follows whatever the registry ended up holding.
    private void OnOpenAtLoginClick(object sender, RoutedEventArgs e) =>
        OpenAtLoginToggle.IsChecked = _startup.SetEnabled(OpenAtLoginToggle.IsChecked == true);

    // Extra space below the footer in expanded mode, on top of the three
    // section heights.
    private const double ExpandedCushion = 60;
}
