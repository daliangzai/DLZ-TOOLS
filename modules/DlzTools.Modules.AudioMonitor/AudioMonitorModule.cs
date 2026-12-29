using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using DlzTools.Core;

namespace DlzTools.Modules.AudioMonitor;

/// <summary>
/// 音频占用监视模块：在悬浮窗里实时列出正在使用扬声器 / 麦克风的程序。
/// 轮询只在悬浮窗可见时运行；窗口位置、大小、置顶与不透明度保存在模块设置里。
/// </summary>
public sealed class AudioMonitorModule : IToolModule, INotifyPropertyChanged
{
    private const int PollIntervalMs = 90;
    private const double MinOpacity = 0.4;

    private IModuleContext? _context;
    private Dispatcher? _dispatcher;
    private AudioMonitorSettings _settings = new();
    private AudioMonitorWindow? _window;
    private AudioMonitorView? _view;
    private AudioSessionPoller? _poller;
    private DispatcherTimer? _saveTimer;
    private AudioSnapshot? _pendingSnapshot;
    private int _flushScheduled;
    private int _speakerCount;
    private int _microphoneCount;
    private bool _disposed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsWindowVisible => _window is { IsVisible: true, WindowState: WindowState.Normal };

    private bool IsWindowMinimized => _window is { IsVisible: true, WindowState: WindowState.Minimized };

    public string ToggleButtonText => IsWindowVisible ? "隐藏悬浮窗" : "显示悬浮窗";

    public string StatusText => IsWindowMinimized
        ? "悬浮窗已最小化，轮询已暂停"
        : IsWindowVisible
            ? $"监视中 · 扬声器 {_speakerCount} 个 · 麦克风 {_microphoneCount} 个"
            : "悬浮窗已隐藏，轮询已暂停";

    /// <summary>悬浮窗是否始终置顶。</summary>
    public bool Topmost
    {
        get => _settings.Topmost;
        set
        {
            if (_settings.Topmost == value) return;
            _settings.Topmost = value;
            _window?.ApplyTopmost(value);
            Raise(nameof(Topmost));
            ScheduleSave();
        }
    }

    /// <summary>程序停止占用后，行仍在悬浮窗中保留的秒数（0 ~ 60）。</summary>
    public int LingerSeconds
    {
        get => _settings.LingerSeconds;
        set
        {
            int normalized = Math.Clamp(value, 0, 60);
            if (_settings.LingerSeconds == normalized) return;
            _settings.LingerSeconds = normalized;
            Raise(nameof(LingerSeconds));
            Raise(nameof(LingerLabel));
            ScheduleSave();
        }
    }

    public string LingerLabel => $"{LingerSeconds} 秒";

    /// <summary>悬浮窗不透明度，界面以 40 ~ 100 的百分比表示。</summary>
    public double OpacityPercent
    {
        get => Math.Round(Math.Clamp(_settings.Opacity, MinOpacity, 1.0) * 100.0);
        set
        {
            double normalized = Math.Round(Math.Clamp(value, MinOpacity * 100.0, 100.0) / 100.0, 2);
            if (Math.Abs(normalized - _settings.Opacity) < 0.005) return;
            _settings.Opacity = normalized;
            if (_window is not null) _window.Opacity = normalized;
            Raise(nameof(OpacityPercent));
            Raise(nameof(OpacityLabel));
            ScheduleSave();
        }
    }

    public string OpacityLabel => $"{OpacityPercent:0}%";

    public void Initialize(IModuleContext context)
    {
        _context = context;
        _dispatcher = context.Dispatcher;
        _settings = context.GetSettings<AudioMonitorSettings>();

        // 设置文件可能被手工改坏，这里做一次范围收敛
        _settings.Opacity = Math.Clamp(double.IsFinite(_settings.Opacity) ? _settings.Opacity : 1.0, MinOpacity, 1.0);
        _settings.LingerSeconds = Math.Clamp(_settings.LingerSeconds, 0, 60);
        if (!double.IsFinite(_settings.Width) || _settings.Width < 320) _settings.Width = 452;
        if (!double.IsFinite(_settings.Height) || _settings.Height < 240) _settings.Height = 440;

        context.Log.Info("音频占用监视已就绪");

        if (_settings.WindowVisible)
        {
            // 悬浮窗在后台以低优先级创建并显示，让模块初始化快速返回（Windows 首次创建窗口较慢）
            context.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(ShowInitialWindow));
        }
    }

    private void ShowInitialWindow()
    {
        if (_disposed || !_settings.WindowVisible) return;

        try
        {
            ShowWindow();
        }
        catch (Exception ex)
        {
            _settings.WindowVisible = false;
            _context?.Log.Error("显示音频占用监视悬浮窗失败", ex);
        }
    }

    public FrameworkElement? CreateView() => _view ??= new AudioMonitorView(this);

    public void ToggleWindow()
    {
        if (IsWindowVisible) HideWindow();
        else ShowWindow();
    }

    public void ShowWindow()
    {
        if (_disposed || _context is null) return;

        EnsureWindow();
        if (_window is null) return;

        _window.ApplyTopmost(_settings.Topmost);
        _window.Opacity = Math.Clamp(_settings.Opacity, MinOpacity, 1.0);
        if (_window.WindowState != WindowState.Normal) _window.WindowState = WindowState.Normal;
        if (!_window.IsVisible) _window.Show();

        _settings.WindowVisible = true;
        ScheduleSave();
        StartPolling();
        RaiseVisibility();
    }

    public void HideWindow()
    {
        if (_disposed) return;

        if (_window is { IsVisible: true })
        {
            CaptureWindowBounds();
            _window.Hide();
            _window.ResetRows();
        }

        _settings.WindowVisible = false;
        StopPolling();
        SaveSettingsNow();
        _speakerCount = 0;
        _microphoneCount = 0;
        RaiseVisibility();
    }

    private void EnsureWindow()
    {
        if (_window is not null || _context is null) return;

        _window = new AudioMonitorWindow(this, _settings, OnHideRequested, CaptureWindowBounds, OnWindowStateChanged);
        _window.Closed += OnWindowClosed;
    }

    /// <summary>最小化时停止轮询、还原时恢复；隐藏状态下的状态变化由 ShowWindow / HideWindow 处理。</summary>
    private void OnWindowStateChanged()
    {
        if (_disposed || _window is null || !_window.IsVisible) return;

        if (_window.WindowState == WindowState.Minimized)
        {
            StopPolling();
            _speakerCount = 0;
            _microphoneCount = 0;
            RaiseVisibility();
        }
        else if (_window.WindowState == WindowState.Normal && _settings.WindowVisible)
        {
            StartPolling();
            RaiseVisibility();
        }
    }

    /// <summary>
    /// 用户用 Alt+F4 等方式直接关闭悬浮窗时将其视同隐藏；应用整体退出时窗口同样会关闭，
    /// 因此把状态更新推迟到下一次界面调度，届时若模块已开始释放就什么都不做，保留上次显示状态。
    /// </summary>
    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is Window closed) closed.Closed -= OnWindowClosed;
        if (_disposed || sender is not Window window) return;

        var dispatcher = _dispatcher;
        if (dispatcher is null) return;

        try
        {
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_disposed || !ReferenceEquals(_window, window)) return;

                _window = null;
                _settings.WindowVisible = false;
                StopPolling();
                SaveSettingsNow();
                _speakerCount = 0;
                _microphoneCount = 0;
                RaiseVisibility();
            }));
        }
        catch
        {
            // 调度器正在退出时忽略，此时由 Dispose 收尾
        }
    }

    private void OnHideRequested()
    {
        if (_disposed || !IsWindowVisible) return;
        HideWindow();
    }

    private void CaptureWindowBounds()
    {
        if (_window is null || !_window.IsVisible || _window.WindowState != WindowState.Normal) return;

        _settings.Left = _window.Left;
        _settings.Top = _window.Top;
        if (_window.ActualWidth >= _window.MinWidth) _settings.Width = _window.ActualWidth;
        if (_window.ActualHeight >= _window.MinHeight) _settings.Height = _window.ActualHeight;
        ScheduleSave();
    }

    private void StartPolling()
    {
        if (_poller is not null) return;

        var poller = new AudioSessionPoller(PollIntervalMs, OnSnapshot, OnPollError);
        _poller = poller;
        poller.Start();
    }

    private void StopPolling()
    {
        var poller = _poller;
        _poller = null;
        if (poller is null) return;

        try { poller.Dispose(); }
        catch (Exception ex) { _context?.Log.Warn($"停止音频轮询失败：{ex.Message}"); }
        Interlocked.Exchange(ref _pendingSnapshot, null);
    }

    private void OnSnapshot(AudioSnapshot snapshot)
    {
        if (_disposed) return;

        // 后台线程只保留最新一份快照，由 UI 线程合并刷新，避免界面繁忙时积压
        Interlocked.Exchange(ref _pendingSnapshot, snapshot);
        if (Interlocked.Exchange(ref _flushScheduled, 1) != 0) return;

        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            Interlocked.Exchange(ref _flushScheduled, 0);
            return;
        }

        try
        {
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FlushPending));
        }
        catch
        {
            Interlocked.Exchange(ref _flushScheduled, 0);
        }
    }

    private void FlushPending()
    {
        Interlocked.Exchange(ref _flushScheduled, 0);
        if (_disposed) return;

        var snapshot = Interlocked.Exchange(ref _pendingSnapshot, null);
        if (snapshot is null || _window is null || !_window.IsVisible) return;

        var (speakers, microphones) = _window.ApplySnapshot(snapshot, _settings.LingerSeconds);

        if (speakers != _speakerCount || microphones != _microphoneCount)
        {
            _speakerCount = speakers;
            _microphoneCount = microphones;
            Raise(nameof(StatusText));
        }
    }

    private void OnPollError(Exception exception)
    {
        _context?.Log.Error("轮询音频会话失败", exception);
    }

    private void ScheduleSave()
    {
        if (_disposed) return;

        if (_saveTimer is null)
        {
            if (_dispatcher is null) return;
            _saveTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(500),
            };
            _saveTimer.Tick += (_, _) => SaveSettingsNow();
        }

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveSettingsNow()
    {
        _saveTimer?.Stop();
        if (_context is null) return;

        try
        {
            _context.SaveSettings(_settings);
        }
        catch (Exception ex)
        {
            _context.Log.Warn($"保存音频监视设置失败：{ex.Message}");
        }
    }

    private void RaiseVisibility()
    {
        Raise(nameof(IsWindowVisible));
        Raise(nameof(ToggleButtonText));
        Raise(nameof(StatusText));
    }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _saveTimer?.Stop();
        _saveTimer = null;

        StopPolling();

        if (_window is not null)
        {
            try
            {
                if (_window.IsVisible) CaptureWindowBounds();
                SaveSettingsNow();
            }
            catch (Exception ex)
            {
                _context?.Log.Warn($"保存悬浮窗位置失败：{ex.Message}");
            }

            try
            {
                _window.Closed -= OnWindowClosed;
                if (_window.IsVisible) _window.Close();
            }
            catch (Exception ex)
            {
                _context?.Log.Warn($"关闭悬浮窗失败：{ex.Message}");
            }
            _window = null;
        }

        _view = null;
        _context = null;
        _dispatcher = null;
    }
}
