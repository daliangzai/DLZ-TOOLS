using DlzTools.Modules.AudioMonitor.Interop;

namespace DlzTools.Modules.AudioMonitor;

/// <summary>在专用 MTA 后台线程上按固定间隔轮询音频会话，结果通过回调送出。</summary>
internal sealed class AudioSessionPoller : IDisposable
{
    private readonly int _intervalMs;
    private readonly Action<AudioSnapshot> _onSnapshot;
    private readonly Action<Exception> _onError;
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _thread;

    public AudioSessionPoller(int intervalMs, Action<AudioSnapshot> onSnapshot, Action<Exception> onError)
    {
        _intervalMs = intervalMs;
        _onSnapshot = onSnapshot;
        _onError = onError;
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "DlzTools.AudioMonitor",
        };
    }

    public void Start() => _thread.Start();

    private void Run()
    {
        int hr = CoreAudioInterop.CoInitializeEx(IntPtr.Zero, AudioConstants.CoInitMultithreaded);
        try
        {
            using var probe = new AudioSessionProbe();
            bool errorReported = false;
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var snapshot = probe.Capture();
                    errorReported = false;
                    _onSnapshot(snapshot);
                }
                catch (Exception ex)
                {
                    // 连续失败只报告一次，避免刷屏日志
                    if (!errorReported)
                    {
                        errorReported = true;
                        _onError(ex);
                    }
                }

                if (_cts.Token.WaitHandle.WaitOne(_intervalMs)) break;
            }
        }
        finally
        {
            if (hr >= 0) CoreAudioInterop.CoUninitialize();
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try
        {
            if (_thread.IsAlive && Thread.CurrentThread != _thread) _thread.Join(1500);
        }
        catch
        {
            // 线程退出失败不影响模块停用
        }
        _cts.Dispose();
    }
}
