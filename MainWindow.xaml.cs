using System.ComponentModel;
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

        var defaults = AppConfig.LoadFiles();
        var userSettings = UserSettings.Load();
        var config = defaults.With(userSettings);
        IRecycleBinService service = config.IsDemo
            ? new MockRecycleBinService()
            : new SharePointRecycleBinService(config, () => new WindowInteropHelper(this).Handle);
        var settings = new SettingsViewModel(userSettings, defaults, config)
        {
            RequestRestart = Restart,
            OpenFolder = path => System.Diagnostics.Process.Start("explorer.exe", $"\"{path}\""),
        };
        var vm = new MainViewModel(service, AppState.Load(config.IsDemo), settings: settings);
        vm.PickExportPath = PickExportPath;
        DataContext = vm;
        // Sign-in may open the Windows account broker, which needs our window handle.
        Loaded += (_, _) => vm.Start();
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
        // Ask anyway, because the user may not realise the restore is unfinished.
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

    /// <summary>Starts a fresh copy and closes this one, so new connection settings take effect.</summary>
    private void Restart()
    {
        if (Environment.ProcessPath is not { } exe) return;
        System.Diagnostics.Process.Start(exe);
        Application.Current.Shutdown();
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
