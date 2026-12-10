using System.Windows;
using System.Windows.Threading;
using Recyclr.Services;

namespace Recyclr;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        Log.Prune();
        Log.Info($"Recyclr {AppInfo.VersionText} started on {AppInfo.Environment}");

        // A crash should leave a trace for whoever has to work out why.
        DispatcherUnhandledException += (_, args) => Log.Error("Unhandled error", args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Unhandled error (fatal)", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => Log.Error("Unobserved task error", args.Exception);

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("Recyclr closed");
        base.OnExit(e);
    }
}
