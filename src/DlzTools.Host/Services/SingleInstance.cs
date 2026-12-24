using System.Threading;

namespace DlzTools.Host.Services;

/// <summary>
/// 单实例控制：命名 Mutex 判断首实例，命名事件通知首实例把主窗口带到前台。
/// 事件监听放在后台线程，不占用 UI 线程。
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle? _showEvent;
    private readonly EventWaitHandle? _stopEvent;
    private readonly Thread? _listener;
    private bool _disposed;

    public bool IsFirstInstance { get; }

    /// <summary>在后台线程触发；宿主应切回 UI 线程再操作窗口。</summary>
    public event Action? ShowRequested;

    public SingleInstance(string mutexName, string eventName)
    {
        _mutex = new Mutex(initiallyOwned: true, mutexName, out var createdNew);
        IsFirstInstance = createdNew;

        if (createdNew)
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            _stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset);
            _listener = new Thread(ListenLoop)
            {
                IsBackground = true,
                Name = "DLZ-TOOLS.SingleInstance",
            };
            _listener.Start();
        }
        else
        {
            // 第二个实例：通知已运行的实例显示窗口，然后自行退出
            try
            {
                using var showEvent = EventWaitHandle.OpenExisting(eventName);
                showEvent.Set();
            }
            catch
            {
                // 首实例尚未创建好事件时忽略，用户可再次启动
            }
        }
    }

    private void ListenLoop()
    {
        try
        {
            var handles = new WaitHandle[] { _showEvent!, _stopEvent! };
            while (true)
            {
                var index = WaitHandle.WaitAny(handles);
                if (index == 1) break;
                try { ShowRequested?.Invoke(); } catch { }
            }
        }
        catch
        {
            // 退出时句柄已关闭，正常结束
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _stopEvent?.Set(); } catch { }
        try { _listener?.Join(500); } catch { }
        try { _stopEvent?.Dispose(); } catch { }
        try { _showEvent?.Dispose(); } catch { }
        try { _mutex.Dispose(); } catch { }
    }
}
