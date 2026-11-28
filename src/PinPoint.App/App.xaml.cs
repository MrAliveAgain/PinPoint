using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using PinPoint.Core.Diagnostics;
using PinPoint.Core.Shell;

namespace PinPoint;

public partial class App : Application
{
    private AppHost? _host;

    public App()
    {
        InitializeComponent();

        // Tray app: closing every window must not end the process.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;

        UnhandledException += (_, e) =>
        {
            Log.Error("Unhandled UI exception", e.Exception);
            e.Handled = true; // keep pins alive rather than crash mid-game
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Error("Fatal exception", e.ExceptionObject as Exception);
            _host?.RestoreExternalWindows();
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("Unobserved task exception", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Log.Info($"Starting PinPoint {typeof(App).Assembly.GetName().Version}");

        _host = new AppHost(DispatcherQueue.GetForCurrentThread());
        _host.Start();

        // A second launch redirects here: show the window.
        // "PinPoint.exe --exit" asks the running copy to quit properly (pinned windows put back, everything saved).
        // "PinPoint.exe --run peekPins" runs any action in the running copy (handy for a Stream Deck, AutoHotkey,
        // a desktop shortcut... the ids are the shortcut names in settings.json).
        AppInstance.GetCurrent().Activated += (_, e) =>
        {
            string arguments = e.Kind == ExtendedActivationKind.Launch &&
                e.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch ? launch.Arguments ?? string.Empty : string.Empty;
            string[] parts = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            bool exit = parts.Contains("--exit", StringComparer.OrdinalIgnoreCase);
            bool settings = parts.Contains("--settings", StringComparer.OrdinalIgnoreCase); // straight to the Settings page
            int run = Array.FindIndex(parts, p => p.Equals("--run", StringComparison.OrdinalIgnoreCase));
            string? command = run >= 0 && run + 1 < parts.Length ? parts[run + 1].Trim('"') : null;

            _host.Dispatcher.TryEnqueue(() =>
            {
                if (exit) _host.Exit();
                else if (command is not null) _host.RunCommand(command);
                else _host.ShowManager(settings ? Views.ManagerWindow.SettingsPageTag : null);
            });
        };

        bool background = Environment.GetCommandLineArgs().Contains(StartupRegistration.BackgroundArgument, StringComparer.OrdinalIgnoreCase);
        if (!background) _host.ShowManager();
    }
}
