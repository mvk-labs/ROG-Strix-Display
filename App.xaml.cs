using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using RogBrightness.Services;

namespace RogBrightness;

public partial class App : System.Windows.Application
{
    private const string MutexName = "Local\\ROGParlaklikKontrol_WPF_Mutex";
    private const string ShowEventName = "Local\\ROGParlaklikKontrol_WPF_ShowEvent";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private CancellationTokenSource? _ipcCts;
    private Task? _wakeTask;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => a.Equals("--self-test", StringComparison.OrdinalIgnoreCase)))
        {
            RunSelfTest();
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += (_, exArgs) =>
        {
            LogError("Dispatcher", exArgs.Exception);
            exArgs.Handled = false;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, exArgs) =>
        {
            if (exArgs.ExceptionObject is Exception ex) LogError("AppDomain", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, exArgs) =>
        {
            LogError("UnobservedTask", exArgs.Exception);
            exArgs.SetObserved();
        };

        _singleInstanceMutex = new Mutex(true, MutexName, out var isNew);
        if (!isNew)
        {
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(ShowEventName);
                existingEvent.Set();
            }
            catch { }
            Shutdown(0);
            return;
        }

        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        var config = ConfigService.Load();
        ThemeService.Apply(config.ThemeId);
        MainWindow window;
        try
        {
            window = new MainWindow(config);
        }
        catch (Exception ex)
        {
            LogError("Startup", ex);
            System.Windows.MessageBox.Show(ex.Message, "ROG Strix Display Başlatma Hatası", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        MainWindow = window;
        StartWakeListener(window);

        var startMinArg = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinArg)
        {
            // Kullanıcı simgeye tıklayarak açtığında her zaman hemen pencereyi göster.
            // Windows açılışında (--minimized ile) tepside gizli başlar.
            window.Show();
        }
        else
        {
            window.EnsureOverlayOnSilentStart();
        }
    }

    private void StartWakeListener(MainWindow window)
    {
        if (_showWindowEvent == null) return;
        _ipcCts = new CancellationTokenSource();
        var token = _ipcCts.Token;
        var waitEvent = _showWindowEvent;

        _wakeTask = Task.Run(() =>
        {
            WaitHandle[] handles = { waitEvent, token.WaitHandle };
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var idx = WaitHandle.WaitAny(handles);
                    if (idx == 0)
                    {
                        window.Dispatcher.BeginInvoke(window.BringToFront);
                    }
                    else
                    {
                        break;
                    }
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _ipcCts?.Cancel(); } catch { }
        try { _wakeTask?.Wait(500); } catch { }
        _ipcCts?.Dispose();
        _showWindowEvent?.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static void LogError(string source, Exception ex)
    {
        try
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "error.log");
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }
    }

    private static void RunSelfTest()
    {
        var cfg = ConfigService.Load();
        var ddc = new MonitorDdcService(cfg.PreferredModel);
        var monitors = ddc.DetectMonitors();
        var target = ddc.GetCurrentTarget();
        var (_, dwcEntries) = GameDetectorService.LoadDwcGames();
        var activeGame = GameDetectorService.DetectRunningGame(cfg.Games, cfg.DetectD3dFullscreen, cfg.UseDwcGameList);

        var mediaBlocked = MediaGuardService.ShouldBlockIdleBlackout(
            cfg.Games, cfg.DetectD3dFullscreen, cfg.UseDwcGameList, out var mediaReason);

        var appVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "4.1.1";
        var report = string.Join(Environment.NewLine, new[]
        {
            $"ROG STRIX DISPLAY v{appVersion} SELF-TEST OK",
            $"ConfigPath: {ConfigService.ConfigPath}",
            $"MonitorsFound: {monitors.Count}",
            $"Monitors: {string.Join(" | ", monitors.Select(m => $"{m.Model}@{m.Device} B={m.Brightness}% C={m.Contrast}% Primary={m.IsPrimary}"))}",
            $"Target: {(target != null ? target.DisplayLabel : "NONE")}",
            $"DwcGamesCount: {dwcEntries.Count}",
            $"UserGamesCount: {cfg.Games.Count}",
            $"ActiveGame: {activeGame ?? "none"}",
            $"MediaGuardBlocked: {mediaBlocked} ({(string.IsNullOrEmpty(mediaReason) ? "clear" : mediaReason)})",
            $"StartupEnabled: {StartupService.IsEnabled()}",
        });

        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "self-test-report.txt"), report);
        Console.WriteLine(report);
    }
}
