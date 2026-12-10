#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Recyclr.ViewModels;

namespace Recyclr;

/// <summary>
/// Dev-only: when RECYCLR_SNAPSHOT is set to a folder, renders the window to PNGs
/// (idle, after "Review &amp; restore", mid-restore) and exits. Used for design review.
/// </summary>
internal static class DebugSnapshot
{
    public static void Attach(Window window)
    {
        var dir = Environment.GetEnvironmentVariable("RECYCLR_SNAPSHOT");
        if (string.IsNullOrEmpty(dir)) return;

        window.ContentRendered += async (_, _) =>
        {
            var vm = (MainViewModel)window.DataContext;
            await vm.Initialization;

            // Start screen: pick a site (the sample Finance site) before anything loads.
            if (vm.IsSiteChooserVisible)
            {
                await Task.Delay(600);
                Save(window, Path.Combine(dir, "0-site-chooser.png"));
                var finance = vm.RecentSites.Select(r => r.Site).Concat(vm.SiteResults).First(s => s.Title == "Finance");
                await vm.OpenSiteAsync(finance);
            }
            await Task.Delay(500);
            Save(window, Path.Combine(dir, "1-idle.png"));

            // The sidebar site switcher: recent sites, then followed ones, with no "Searching…" flash.
            vm.OpenSitePickerCommand.Execute(null);
            await Task.Delay(400);
            var sitePopup = (System.Windows.Controls.Primitives.Popup)window.FindName("SitePopup");
            SaveElement((FrameworkElement)sitePopup.Child, Path.Combine(dir, "1a-site-switcher.png"));
            vm.IsSitePickerOpen = false;

            vm.PickExportPath = _ => Path.Combine(dir, "export.csv");
            vm.ExportCommand.Execute(null);
            await Task.Delay(700);
            Save(window, Path.Combine(dir, "1b-exported.png"));

            // Person filter: the picker (its own window, so rendered on its own), then a person picked.
            vm.OpenPersonPickerCommand.Execute(null);
            await Task.Delay(400);
            var popup = (System.Windows.Controls.Primitives.Popup)window.FindName("PersonPopup");
            SaveElement((FrameworkElement)popup.Child, Path.Combine(dir, "1c-person-picker.png"));
            vm.PickPersonCommand.Execute(vm.PersonResults[2]);
            await Task.Delay(400);
            Save(window, Path.Combine(dir, "1d-person-filtered.png"));
            vm.ClearFiltersCommand.Execute(null);
            await Task.Delay(300);

            // Sorting: by name (A to Z), then by size twice (largest first, then smallest), then back.
            vm.SortCommand.Execute("Name");
            await Task.Delay(400);
            Save(window, Path.Combine(dir, "1i-sort-name.png"));
            vm.SortCommand.Execute("Size");
            vm.SortCommand.Execute("Size");
            await Task.Delay(400);
            Save(window, Path.Combine(dir, "1j-sort-size-asc.png"));
            vm.SortCommand.Execute("Deleted");
            await Task.Delay(300);

            // Date filter: the presets popup, then a custom range applied.
            vm.OpenDatePickerCommand.Execute(null);
            vm.CustomFrom = new DateTime(2026, 11, 28);
            vm.CustomTo = new DateTime(2026, 11, 30);
            await Task.Delay(400);
            var datePopup = (System.Windows.Controls.Primitives.Popup)window.FindName("DatePopup");
            SaveElement((FrameworkElement)datePopup.Child, Path.Combine(dir, "1g-date-picker.png"));
            vm.ApplyCustomDatesCommand.Execute(null);
            await Task.Delay(400);
            Save(window, Path.Combine(dir, "1h-date-filtered.png"));
            vm.ClearFiltersCommand.Execute(null);
            await Task.Delay(300);

            // Deletion events page, then "Review & restore" from its row (lands back on the bin).
            vm.IsEventsPage = true;
            await Task.Delay(400);
            Save(window, Path.Combine(dir, "1e-events.png"));
            vm.ReviewEventRowCommand.Execute(vm.DeletionEvents[0]);
            await Task.Delay(700);
            Save(window, Path.Combine(dir, "1f-event-review.png"));
            vm.ClearFiltersCommand.Execute(null);
            await Task.Delay(300);

            vm.ReviewEventCommand.Execute(null);
            await Task.Delay(700);
            Save(window, Path.Combine(dir, "2-selected.png"));

            vm.RestoreCommand.Execute(null);
            await Task.Delay(1400);
            Save(window, Path.Combine(dir, "3-restoring.png"));

            await Task.Delay(3000);
            Save(window, Path.Combine(dir, "4-done.png"));

            // Sample data has name conflicts; resolve them by keeping both.
            if (vm.KeepBothCommand.CanExecute(null))
            {
                vm.KeepBothCommand.Execute(null);
                await Task.Delay(1500);
                Save(window, Path.Combine(dir, "5-kept-both.png"));
            }

            // Start a long restore and cancel it partway.
            vm.SelectAllCommand.Execute(null);
            vm.RestoreCommand.Execute(null);
            await Task.Delay(600);
            Save(window, Path.Combine(dir, "6-restoring-with-cancel.png"));
            vm.CancelRestoreCommand.Execute(null);
            Save(window, Path.Combine(dir, "7-stopping.png"));
            await Task.Delay(800);
            Save(window, Path.Combine(dir, "8-cancelled.png"));

            // Restore history: every run above, newest first; export the latest one.
            await Task.Delay(500);
            vm.IsHistoryPage = true;
            await Task.Delay(400);
            Save(window, Path.Combine(dir, "9-history.png"));
            if (vm.HistoryRuns.Count > 0)
            {
                vm.PickExportPath = _ => Path.Combine(dir, "run.csv");
                vm.ExportRunCommand.Execute(vm.HistoryRuns[0]);
                await Task.Delay(800);
            }

            // Settings: as loaded, then with invalid entries (never saved, so no real settings change).
            vm.IsSettingsPage = true;
            await Task.Delay(400);
            Save(window, Path.Combine(dir, "10-settings.png"));
            vm.Settings.ClientId = "not-a-guid";
            vm.Settings.MinItems = "5";
            await Task.Delay(300);
            Save(window, Path.Combine(dir, "11-settings-errors.png"));

            // First-run setup, empty and then with a client ID typed (not saved).
            // Cleared first so these screenshots never show the real connection (they go in the README).
            ((MainWindow)window).ShowSetup();
            var setup = (MainViewModel)window.DataContext;
            setup.Settings.ClientId = "";
            setup.Settings.Tenant = "";
            await Task.Delay(500);
            Save(window, Path.Combine(dir, "12-setup.png"));
            setup.Settings.ClientId = "0f3c2a71-5b8e-4d9a-a1c6-7e2b9d4f8a10";
            await Task.Delay(300);
            Save(window, Path.Combine(dir, "13-setup-filled.png"));

            window.Close();
        };
    }

    private static void SaveElement(FrameworkElement element, string path)
    {
        element.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
        var dpi = VisualTreeHelper.GetDpi(element);
        var bmp = new RenderTargetBitmap(
            (int)(element.ActualWidth * dpi.DpiScaleX) + 40, (int)(element.ActualHeight * dpi.DpiScaleY) + 40,
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, element.ActualWidth + 40, element.ActualHeight + 40));
        bmp.Render(dv);
        bmp.Render(element);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static void Save(Window window, string path)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
        var root = (FrameworkElement)window.Content;
        var dpi = VisualTreeHelper.GetDpi(window);
        var bmp = new RenderTargetBitmap(
            (int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);

        // Paint the window background first; the root border itself is transparent.
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        bmp.Render(dv);
        bmp.Render(root);

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
#endif
