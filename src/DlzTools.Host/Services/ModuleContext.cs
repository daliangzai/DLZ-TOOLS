using System.Windows.Input;
using System.Windows.Threading;
using DlzTools.Core;

namespace DlzTools.Host.Services;

/// <summary>模块上下文实现：把日志、设置、热键、通知等宿主能力封装给单个模块。</summary>
internal sealed class ModuleContext : IModuleContext, IDisposable
{
    private readonly SettingsStore _settings;
    private readonly HotkeyService _hotkeys;
    private readonly IHostBridge _bridge;
    private readonly LogService _rootLog;
    private readonly List<IDisposable> _hotkeyRegistrations = new();
    private readonly object _gate = new();
    private bool _disposed;

    public string ModuleId { get; }
    public IModuleLog Log { get; }
    public Dispatcher Dispatcher => _bridge.Dispatcher;

    public ModuleContext(ModuleEntry entry, SettingsStore settings, HotkeyService hotkeys, IHostBridge bridge, LogService rootLog)
    {
        ModuleId = entry.Manifest.Id;
        _settings = settings;
        _hotkeys = hotkeys;
        _bridge = bridge;
        _rootLog = rootLog;
        Log = rootLog.ForModule(ModuleId);
    }

    public T GetSettings<T>() where T : new() => _settings.GetModuleSettings<T>(ModuleId);

    public void SaveSettings<T>(T settings) => _settings.SaveModuleSettings(ModuleId, settings);

    public IDisposable RegisterHotkey(ModifierKeys modifiers, Key key, Action callback)
    {
        var registration = _hotkeys.Register(modifiers, key, callback);
        lock (_gate)
        {
            if (_disposed)
            {
                registration.Dispose();
                throw new ObjectDisposedException(nameof(IModuleContext));
            }
            _hotkeyRegistrations.Add(registration);
        }
        return registration;
    }

    public void Notify(string title, string message)
    {
        if (_disposed) return;
        _bridge.Notify(title, message);
    }

    public void ShowMainWindow() => _bridge.ShowMainWindow();

    public void Dispose()
    {
        List<IDisposable> registrations;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            registrations = new List<IDisposable>(_hotkeyRegistrations);
            _hotkeyRegistrations.Clear();
        }

        foreach (var registration in registrations)
        {
            try { registration.Dispose(); }
            catch (Exception ex) { _rootLog.Error($"[{ModuleId}] 注销热键失败", ex); }
        }
    }
}
