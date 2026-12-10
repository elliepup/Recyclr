using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Recyclr.Models;
using Recyclr.Services;
using Recyclr.ViewModels;

namespace Recyclr;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        Connect();
        // Sign-in may open the Windows account broker, which needs our window handle.
        Loaded += (_, _) => ((MainViewModel)DataContext).Start();
        SourceInitialized += (_, _) => UseRoundedCorners();
        StateChanged += (_, _) => OnWindowStateChanged();
#if DEBUG
        DebugSnapshot.Attach(this);
#endif
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (DataContext is not MainViewModel { IsRestoring: true } vm) return;

        // Closing mid-restore loses nothing: each item is either back or still in the bin.
        // Ask anyway, because the user may not realize the restore is unfinished.
        var answer = MessageBox.Show(this,
            $"A restore is still running ({vm.RestoreProgressText} items done).\n\n" +
            "If you close now, items already restored stay restored and the rest stay in the recycle bin. " +
            "You can restore them later.\n\nClose anyway?",
            "Recyclr", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) e.Cancel = true;
    }

    private string? PickExportPath(string suggestedName)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = suggestedName,
            DefaultExt = ".csv",
            Filter = "CSV file (*.csv)|*.csv",
            AddExtension = true,
            OverwritePrompt = true,
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private enum Mode { Setup, Sample, Live }

#if DEBUG
    /// <summary>For the debug snapshot: the setup screen without touching any settings.</summary>
    internal void ShowSetup() => Connect(Mode.Setup);
#endif

    /// <summary>
    /// Builds the service and view model from the saved settings, and swaps them in. Called at
    /// start, and again when the connection settings change, so no restart is needed.
    /// With no client ID the setup screen shows, unless sample data was asked for.
    /// </summary>
    private void Connect(Mode? requested = null)
    {
        var defaults = AppConfig.LoadFiles();
        var userSettings = UserSettings.Load();
        var config = defaults.With(userSettings);
        var mode = requested
                   ?? (Environment.GetEnvironmentVariable("RECYCLR_DEMO") == "1" ? Mode.Sample
                       : string.IsNullOrWhiteSpace(config.ClientId) ? Mode.Setup : Mode.Live);

        Log.Info(mode == Mode.Live
            ? $"Connecting: client ID {config.ClientId}, tenant {config.Tenant}, {string.Join(", ", config.SharePointScopes)}"
            : $"Mode: {mode}");

        // Sample data pins the clock to its own "now"; real data needs the real one.
        Format.Clock = () => DateTime.Now;
        IRecycleBinService service = mode == Mode.Live
            ? new SharePointRecycleBinService(config, () => new WindowInteropHelper(this).Handle)
            : new MockRecycleBinService();

        var settings = new SettingsViewModel(userSettings, defaults, config)
        {
            RequestReconnect = () => Connect(),
            RequestSampleData = () => Connect(Mode.Sample),
            RequestSetup = () => Connect(Mode.Setup),
            OpenFolder = path => Process.Start("explorer.exe", $"\"{path}\""),
            OpenUrl = url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }),
            CopyText = text => Clipboard.SetText(text),
            RunningMode = mode switch { Mode.Live => "Microsoft 365", Mode.Sample => "Sample data", _ => "Setup" },
            OpenLogs = () => { System.IO.Directory.CreateDirectory(Log.Folder); Process.Start("explorer.exe", $"\"{Log.Folder}\""); },
        };
        var vm = new MainViewModel(service, AppState.Load(mode != Mode.Live), settings: settings, setup: mode == Mode.Setup)
        {
            PickExportPath = PickExportPath,
        };
        DataContext = vm;
        if (IsLoaded) vm.Start();
    }

    private void Row_Click(object sender, MouseButtonEventArgs e)
    {
        // Clicking anywhere on a row toggles it; the checkbox handles its own clicks.
        if (sender is FrameworkElement { DataContext: RecycleItem item })
            item.IsSelected = !item.IsSelected;
    }

    private void SitePicker_Opened(object sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() => { SiteSearchBox.Focus(); Keyboard.Focus(SiteSearchBox); },
            System.Windows.Threading.DispatcherPriority.Input);
    }

    private void PersonPicker_Opened(object sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() => { PersonSearchBox.Focus(); Keyboard.Focus(PersonSearchBox); },
            System.Windows.Threading.DispatcherPriority.Input);
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void Close_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void Maximize_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void OnWindowStateChanged()
    {
        // A maximized chromeless window overhangs the screen by the resize frame.
        var maximized = WindowState == WindowState.Maximized;
        RootBorder.Margin = maximized ? new Thickness(8) : new Thickness(0);
        MaxGlyph.Text = maximized ? "" : "";
    }

    // Ask Windows 11 for native rounded corners on the custom-chrome window.
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void UseRoundedCorners()
    {
        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        int round = 2;
        var hwnd = new WindowInteropHelper(this).Handle;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
    }
}
