using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using DlzTools.Core;

namespace DlzTools.Modules.KeepAwake;

/// <summary>
/// 参考模块 2：防休眠。
/// 展示宿主能力：P/Invoke 系统调用、属性变更通知到模块视图、设置即时保存、停用/退出时自动恢复电源策略。
/// </summary>
public sealed class KeepAwakeModule : IToolModule, INotifyPropertyChanged
{
    private const string HotkeyLabel = "Ctrl+Alt+K";
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private IModuleContext? _context;
    private KeepAwakeSettings _settings = new();
    private IDisposable? _hotkey;
    private KeepAwakeView? _view;
    private bool _isActive;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal bool HotkeyAvailable => _hotkey is not null;

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;

            if (!Apply(value))
            {
                _context?.Notify("DLZ-TOOLS · 防休眠", "设置电源状态失败，请查看日志。");
                return;
            }

            _isActive = value;
            Raise(nameof(IsActive));
            Raise(nameof(ToggleButtonText));
            Raise(nameof(StatusText));
            _context?.Notify("DLZ-TOOLS · 防休眠", value ? "已开启：电脑不会自动睡眠。" : "已关闭：恢复正常电源策略。");
        }
    }

    public bool KeepDisplayOn
    {
        get => _settings.KeepDisplayOn;
        set
        {
            if (_settings.KeepDisplayOn == value) return;
            _settings.KeepDisplayOn = value;
            Raise(nameof(KeepDisplayOn));

            if (_isActive && !Apply(true))
                _context?.Log.Warn("更新防休眠标志失败");

            _context?.SaveSettings(_settings);
        }
    }

    public string ToggleButtonText => _isActive ? "已开启 · 点击关闭" : "已关闭 · 点击开启";

    public string StatusText => _isActive
        ? (_settings.KeepDisplayOn ? "系统与屏幕均保持唤醒" : "系统保持唤醒，屏幕可正常关闭")
        : "当前未干预系统电源策略";

    public void Initialize(IModuleContext context)
    {
        _context = context;
        _settings = context.GetSettings<KeepAwakeSettings>();

        try
        {
            _hotkey = context.RegisterHotkey(ModifierKeys.Control | ModifierKeys.Alt, Key.K, () => IsActive = !IsActive);
        }
        catch (Exception ex)
        {
            context.Log.Warn($"全局热键 {HotkeyLabel} 注册失败：{ex.Message}");
        }

        context.Log.Info("防休眠已就绪");
    }

    public FrameworkElement? CreateView() => _view ??= new KeepAwakeView(this);

    private bool Apply(bool active)
    {
        uint flags = EsContinuous;
        if (active)
        {
            flags |= EsSystemRequired;
            if (_settings.KeepDisplayOn) flags |= EsDisplayRequired;
        }

        uint result = SetThreadExecutionState(flags);
        if (result == 0)
        {
            _context?.Log.Error($"SetThreadExecutionState 失败（Win32 {Marshal.GetLastWin32Error()}）");
            return false;
        }
        return true;
    }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose()
    {
        try { _hotkey?.Dispose(); } catch { }
        _hotkey = null;

        if (_isActive)
        {
            // 恢复系统默认电源策略，避免模块停用后仍然阻止睡眠
            try { SetThreadExecutionState(EsContinuous); } catch { }
            _isActive = false;
        }

        _view = null;
        _context = null;
    }
}
