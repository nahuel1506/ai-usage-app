using System.IO;
using System.Windows;
using System.Windows.Threading;
using AIUsage.Core.Config;
using AIUsage.Modules.Updates;

namespace AIUsage;

public partial class App : Application
{
    private static readonly object CrashLogSync = new();
    private static int handledBurstCount;
    private static DateTimeOffset lastBurstResetUtc = DateTimeOffset.UtcNow;

    protected override async void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        base.OnStartup(e);

        if (e.Args.FirstOrDefault() == AppUpdates.ApplyArgument)
        {
            try
            {
                await AppUpdates.ApplyAsync(e.Args);
                Shutdown();
            }
            catch (Exception error)
            {
                LogCrash("ApplyUpdate", error);
                MessageBox.Show("No se pudo aplicar la actualización. Si la app no vuelve a abrirse, abrí el ejecutable de nuevo.",
                    "AI Usage Intelligence", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
            }
            return;
        }

        var startupSignal = e.Args is [AppUpdates.StartupSignalArgument, var signal] ? signal : null;
        try
        {
            await Task.Run(PortableRuntime.Prepare);
            MainWindow = new MainWindow();
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            MainWindow.Show();
            AppUpdates.SignalStarted(startupSignal);
        }
        catch (Exception error)
        {
            LogCrash("Startup", error);
            if (startupSignal is null)
                MessageBox.Show("No se pudo preparar la aplicación. Revisá el espacio disponible y volvé a abrirla.",
                    "AI Usage Intelligence", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash("UI", e.Exception);
        var now = DateTimeOffset.UtcNow;
        if (now - lastBurstResetUtc > TimeSpan.FromSeconds(15))
        {
            handledBurstCount = 0;
            lastBurstResetUtc = now;
        }
        handledBurstCount++;
        // Guard against infinite dispatcher error loops while shielding transient UI glitches from killing the app/benchmarks.
        if (handledBurstCount <= 5)
        {
            e.Handled = true;
            if (MainWindow is MainWindow mw)
                mw.NotifyRecoverableError(e.Exception);
        }
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            LogCrash("Domain", ex);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogCrash("Task", e.Exception);
        e.SetObserved();
    }

    internal static void LogCrash(string scope, Exception exception)
    {
        try
        {
            var dir = AppConfig.Current.DataDir;
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "crash.log");
            lock (CrashLogSync)
            {
                if (File.Exists(logPath) && new FileInfo(logPath).Length > 128 * 1024)
                    File.WriteAllText(logPath, "");
                var entry = $"[{DateTimeOffset.UtcNow:O}] [{scope}] {exception.GetType().FullName}: {exception.Message}\n{exception.StackTrace}\n\n";
                File.AppendAllText(logPath, entry);
            }
        }
        catch { /* Crash logging must never throw */ }
    }
}
