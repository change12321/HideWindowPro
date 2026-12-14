using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using HideWindowPro.Services;

namespace HideWindowPro;

public partial class App : System.Windows.Application
{
    private static Mutex? _mutex;
    private EventWaitHandle? _showRequest;
    private RegisteredWaitHandle? _showRegistration;

    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Contains(RestartHandoff.Argument, StringComparer.Ordinal) &&
            !await RestartHandoff.WaitForPreviousAsync(e.Args))
        {
            Shutdown(1);
            return;
        }

        bool rescue = e.Args.Contains("--recover", StringComparer.OrdinalIgnoreCase);
        bool silentStart = e.Args.Contains("--silent", StringComparer.OrdinalIgnoreCase);
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, "HideWindowPro_ShowRequest");
        _mutex = new Mutex(true, "HideWindowPro_SingleInstance", out var created);
        if (!created)
        {
            if (rescue)
            {
                L.Apply(AppSettings.Load().Language);
                MessageBox.Show(L.T("程序已在运行，请在设置的维护页执行紧急恢复。"), "baibaiwin");
            }
            if (!silentStart) _showRequest.Set();
            Shutdown();
            return;
        }

        if (!rescue) AppSettings.MigrateLegacy();
        var settings = AppSettings.Load();
        if (rescue)
        {
            L.Apply(settings.Language);
            try
            {
                bool ok = Maintenance.Rescue();
                MessageBox.Show(L.T(ok ? "恢复完成。" : "部分项目未恢复，请保留记录并稍后重试。"), "baibaiwin");
                Shutdown(ok ? 0 : 2);
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "baibaiwin"); Shutdown(2); }
            return;
        }
        ThemeService.Apply(settings.Theme);
        L.Apply(settings.Language);


        // 软件渲染：实测本机 GPU 驱动每进程多占 ~150MB 内存，且本应用无复杂动画，软件渲染开销可忽略
        System.Windows.Media.RenderOptions.ProcessRenderMode =
            System.Windows.Interop.RenderMode.SoftwareOnly;

        // ---- 异常兜底：任何未捕获异常只提示，不闪退 ----
        DispatcherUnhandledException += (_, args) =>
        {
            Log(args.Exception);
            MessageBox.Show(L.F($"出错了，但程序不会退出。\n\n{args.Exception.Message}\n\n详情已记录到日志文件。"),
                L.T("baibaiwin"), MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log(args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) Log(ex);
        };

        base.OnStartup(e);
        var window = new MainWindow(settings);
        MainWindow = window;
        if (silentStart)
            window.StartHidden();
        else
            window.Show();

        var dispatcher = Dispatcher;
        _showRegistration = ThreadPool.RegisterWaitForSingleObject(_showRequest, (_, _) =>
        {
            if (!dispatcher.HasShutdownStarted)
                dispatcher.BeginInvoke((Action)window.RevealMainWindow);
        }, null, Timeout.Infinite, executeOnlyOnce: false);
    }

    private static void Log(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            var path = Path.Combine(AppSettings.Dir, "error.log");
            // 日志只用于排查：超过 512KB 滚到 .old，避免长期使用无限增长
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 512 * 1024)
                    File.Move(path, path + ".old", overwrite: true);
            }
            catch { }
            File.AppendAllText(path,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n\r\n");
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showRegistration?.Unregister(null);
        _showRequest?.Dispose();
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _mutex = null;
        base.OnExit(e);
    }
}
