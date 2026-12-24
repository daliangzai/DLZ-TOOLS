using System.Windows;
using System.Windows.Threading;
using DlzTools.Host.Services;
using DlzTools.Host.ViewModels;
using DlzTools.Host.Views;

namespace DlzTools.Host;

public partial class App : Application
{
    private const string MutexName = @"Local\DLZ-TOOLS.SingleInstance";
    private const string ShowEventName = @"Local\DLZ-TOOLS.ShowMainWindow";

    private SingleInstance? _singleInstance;
    private LogService? _log;
    private SettingsStore? _settings;
    private ModuleManager? _modules;
    private HotkeyService? _hotkeys;
    private TrayService? _tray;
    private MainWindow? _mainWindow;

    /// <summary>为 true 时主窗口关闭不再拦截，允许应用真正退出。</summary>
    public static bool IsExiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppPaths.EnsureCreated();
        _log = new LogService(AppPaths.LogFile);
        _log.Info($"==== DLZ-TOOLS v{AppInfo.Version} 启动 ====");
        InstallGlobalExceptionHandlers(_log);

        try
        {
            _singleInstance = new SingleInstance(MutexName, ShowEventName);
            if (!_singleInstance.IsFirstInstance)
            {
                _log.Info("已有实例在运行，已通知其显示窗口，本实例退出");
                Shutdown(0);
                return;
            }
            _singleInstance.ShowRequested += () => Dispatcher.InvokeAsync(ShowMainWindow);

            _settings = new SettingsStore(AppPaths.SettingsFile, _log);
            _settings.Load();

            _hotkeys = new HotkeyService(_log);
            _tray = new TrayService(_log);
            _tray.ShowRequested += ShowMainWindow;
            _tray.ExitRequested += RequestExit;

            var bridge = new HostBridge(Dispatcher, ShowMainWindow, (title, message) => _tray?.Notify(title, message));
            _modules = new ModuleManager(AppPaths.ModulesDirectory, _settings, _log, _hotkeys, bridge);
            _modules.Discover();
            _modules.StartEnabledModules();

            var viewModel = new MainViewModel(_modules);
            _mainWindow = new MainWindow(viewModel);
            MainWindow = _mainWindow;

            var smokeTest = e.Args.Any(a => string.Equals(a, "--smoke-test", StringComparison.OrdinalIgnoreCase));
            if (smokeTest)
            {
                _log.Info($"冒烟测试模式：不显示主窗口；运行中模块 {viewModel.Modules.Count(m => m.IsEnabled)}/{viewModel.Modules.Count}");
                var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
                {
                    Interval = TimeSpan.FromMilliseconds(1200),
                };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    _log?.Info("冒烟测试结束");
                    RequestExit();
                };
                timer.Start();
            }
            else
            {
                _mainWindow.Show();
            }

            _log.Info($"宿主启动完成：发现 {_modules.Modules.Count} 个模块");
        }
        catch (Exception ex)
        {
            _log.Error("启动失败", ex);
            MessageBox.Show(
                $"DLZ-TOOLS 启动失败：{ex.Message}\n\n详细信息已写入日志：{AppPaths.LogFile}",
                "DLZ-TOOLS", MessageBoxButton.OK, MessageBoxImage.Error);
            IsExiting = true;
            Shutdown(1);
        }
    }

    private void InstallGlobalExceptionHandlers(LogService log)
    {
        // UI 线程异常：记录后继续运行，避免单个界面故障带崩整个工具箱
        DispatcherUnhandledException += (_, args) =>
        {
            log.Error("未处理的 UI 异常", args.Exception);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            log.Error("未处理的应用程序域异常", args.ExceptionObject as Exception);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            log.Error("未观察到的任务异常", args.Exception);
            args.SetObserved();
        };
    }

    /// <summary>把主窗口带到前台（托盘、单实例唤醒、模块调用都会走到这里）。</summary>
    private void ShowMainWindow()
    {
        if (_mainWindow is null) return;
        try
        {
            if (!_mainWindow.IsVisible) _mainWindow.Show();
            if (_mainWindow.WindowState == WindowState.Minimized) _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Activate();
            _mainWindow.Topmost = true;
            _mainWindow.Topmost = false;
            _mainWindow.Focus();
        }
        catch (Exception ex)
        {
            _log?.Error("显示主窗口失败", ex);
        }
    }

    public void RequestExit()
    {
        if (IsExiting) return;
        IsExiting = true;
        Shutdown(0);
    }

    public void NotifyFromTray(string title, string message) => _tray?.Notify(title, message);

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        IsExiting = true;
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsExiting = true;
        _log?.Info("正在退出…");

        try { _modules?.ShutdownAll(); }
        catch (Exception ex) { _log?.Error("关闭模块时出错", ex); }

        try { _mainWindow?.Close(); } catch { }

        _tray?.Dispose();
        _hotkeys?.Dispose();
        _singleInstance?.Dispose();

        _log?.Info($"==== DLZ-TOOLS 已退出 (code {e.ApplicationExitCode}) ====");
        _log?.Dispose();

        base.OnExit(e);
    }
}
