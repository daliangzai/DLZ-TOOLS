using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using DlzTools.Core;

namespace DlzTools.Modules.QuickNote;

/// <summary>
/// 参考模块 1：快捷便签。
/// 展示宿主能力：全局热键、按需创建 WPF 窗口、模块私有设置与防抖保存、优雅降级（热键被占用仍可用）。
/// </summary>
public sealed class QuickNoteModule : IToolModule
{
    private const string HotkeyLabel = "Ctrl+Alt+N";

    private IModuleContext? _context;
    private QuickNoteSettings _settings = new();
    private IDisposable? _hotkey;
    private QuickNoteWindow? _window;
    private QuickNoteSettingsView? _view;
    private DispatcherTimer? _saveTimer;
    private bool _allowWindowClose;
    private bool _dirty;
    private bool _disposed;

    internal bool HotkeyAvailable => _hotkey is not null;

    public void Initialize(IModuleContext context)
    {
        _context = context;
        _settings = context.GetSettings<QuickNoteSettings>();
        _settings.Text ??= string.Empty;

        try
        {
            _hotkey = context.RegisterHotkey(ModifierKeys.Control | ModifierKeys.Alt, Key.N, ToggleWindow);
        }
        catch (Exception ex)
        {
            // 热键冲突不致命：界面里的按钮仍然可以打开便签
            context.Log.Warn($"全局热键 {HotkeyLabel} 注册失败：{ex.Message}");
        }

        context.Log.Info("快捷便签已就绪");
    }

    public FrameworkElement? CreateView() => _view ??= new QuickNoteSettingsView(this);

    internal void ToggleWindow()
    {
        if (_window is { IsVisible: true })
        {
            FlushAndSave();
            _window.Hide();
        }
        else
        {
            OpenWindow();
        }
    }

    internal void OpenWindow()
    {
        EnsureWindow();
        if (_window is null) return;

        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.FocusEditor();
    }

    private void EnsureWindow()
    {
        if (_window is not null) return;

        _window = new QuickNoteWindow(_settings.Text, OnTextChanged);
        _window.Closing += (_, e) =>
        {
            if (_allowWindowClose) return;
            // 关闭按钮等同隐藏，保留便签实例和未保存文本
            e.Cancel = true;
            FlushAndSave();
            _window?.Hide();
        };
    }

    private void OnTextChanged(string text)
    {
        _settings.Text = text;
        _dirty = true;

        if (_saveTimer is null)
        {
            // 停止输入 700ms 后写盘，避免每次按键都触发文件 IO
            _saveTimer = new DispatcherTimer(DispatcherPriority.Background, _context!.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(700),
            };
            _saveTimer.Tick += (_, _) => SaveNow();
        }

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void FlushAndSave()
    {
        if (_window is not null) _settings.Text = _window.NoteText;
        SaveNow();
    }

    private void SaveNow()
    {
        _saveTimer?.Stop();
        if (!_dirty) return;

        try
        {
            _context?.SaveSettings(_settings);
            _dirty = false;
        }
        catch (Exception ex)
        {
            _context?.Log.Warn($"保存便签失败：{ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _hotkey?.Dispose(); } catch { }
        _hotkey = null;

        if (_window is not null)
        {
            try
            {
                _settings.Text = _window.NoteText;
                _dirty = true;
                SaveNow();
                _allowWindowClose = true;
                _window.Close();
            }
            catch (Exception ex)
            {
                _context?.Log.Warn($"关闭便签窗口失败：{ex.Message}");
            }
            _window = null;
        }
        else
        {
            SaveNow();
        }

        _saveTimer = null;
        _view = null;
        _context = null;
    }
}
