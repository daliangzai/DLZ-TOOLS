using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace DlzTools.Host.Services;

/// <summary>
/// 全局热键服务：创建一个消息专用窗口接收 WM_HOTKEY，回调统一投递到 UI 线程执行并捕获异常。
/// 必须在 UI 线程创建。
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private readonly LogService _log;
    private readonly HwndSource _source;
    private readonly IntPtr _hwnd;
    private readonly Dictionary<int, Action> _callbacks = new();
    private readonly object _gate = new();
    private int _nextId;
    private bool _disposed;

    public HotkeyService(LogService log)
    {
        _log = log;
        var parameters = new HwndSourceParameters("DlzToolsHotkeySink")
        {
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE
            WindowStyle = 0,
            Width = 0,
            Height = 0,
        };
        _source = new HwndSource(parameters);
        _hwnd = _source.Handle;
        _source.AddHook(WndProc);
    }

    /// <summary>注册全局热键。冲突时抛出 InvalidOperationException。</summary>
    public IDisposable Register(ModifierKeys modifiers, Key key, Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) throw new ArgumentException("不支持的按键。", nameof(key));

        uint mods = ModNoRepeat;
        if ((modifiers & ModifierKeys.Alt) != 0) mods |= ModAlt;
        if ((modifiers & ModifierKeys.Control) != 0) mods |= ModControl;
        if ((modifiers & ModifierKeys.Shift) != 0) mods |= ModShift;
        if ((modifiers & ModifierKeys.Windows) != 0) mods |= ModWin;

        int id = Interlocked.Increment(ref _nextId);
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(HotkeyService));
            if (!RegisterHotKey(_hwnd, id, mods, vk))
            {
                int err = Marshal.GetLastWin32Error();
                throw new InvalidOperationException(
                    $"无法注册全局热键 {Format(modifiers, key)}，可能已被其他程序占用（Win32 错误 {err}）。");
            }
            _callbacks[id] = callback;
        }

        _log.Info($"全局热键已注册：{Format(modifiers, key)} (id={id})");
        return new Registration(this, id);
    }

    private void Unregister(int id)
    {
        lock (_gate)
        {
            if (!_callbacks.Remove(id)) return;
            if (!_disposed) UnregisterHotKey(_hwnd, id);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmHotkey) return IntPtr.Zero;

        int id = wParam.ToInt32();
        Action? callback;
        lock (_gate)
        {
            _callbacks.TryGetValue(id, out callback);
        }

        if (callback is not null)
        {
            // 不在 WndProc 内直接执行，避免重入；异常在 UI 线程兜底
            _source.Dispatcher.InvokeAsync(() =>
            {
                try { callback(); }
                catch (Exception ex) { _log.Error($"全局热键回调异常 (id={id})", ex); }
            });
        }

        handled = true;
        return IntPtr.Zero;
    }

    private static string Format(ModifierKeys modifiers, Key key)
    {
        var parts = new List<string>(4);
        if ((modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
        if ((modifiers & ModifierKeys.Windows) != 0) parts.Add("Win");
        parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var id in _callbacks.Keys.ToArray())
            {
                try { UnregisterHotKey(_hwnd, id); } catch { }
            }
            _callbacks.Clear();
        }
        try
        {
            _source.RemoveHook(WndProc);
            _source.Dispose();
        }
        catch { }
    }

    private sealed class Registration(HotkeyService owner, int id) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            if (owner._source.Dispatcher.CheckAccess())
            {
                owner.Unregister(id);
            }
            else
            {
                // UnregisterHotKey 需在注册它的线程调用
                owner._source.Dispatcher.InvokeAsync(() => owner.Unregister(id));
            }
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
