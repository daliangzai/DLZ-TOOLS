using System.Runtime.InteropServices;
using System.Windows.Media;
using DlzTools.Modules.AudioMonitor.Interop;

namespace DlzTools.Modules.AudioMonitor;

internal enum AudioFlow
{
    Render,
    Capture,
}

/// <summary>某个程序在某个设备上的当前占用（同一 exe 在同一设备上的多个会话已合并）。</summary>
internal sealed record AudioUsage
{
    public required AudioFlow Flow { get; init; }
    public required uint Pid { get; init; }
    public string? ExePath { get; init; }
    public required string DisplayName { get; init; }
    public ImageSource? Icon { get; init; }
    public required string DeviceId { get; init; }
    public required string DeviceName { get; init; }
    public float Peak { get; init; }

    public string RowKey => (string.IsNullOrEmpty(ExePath) ? $"pid:{Pid}" : ExePath) + "|" + DeviceId;
}

internal sealed class AudioSnapshot
{
    public static readonly AudioSnapshot Empty = new(Array.Empty<AudioUsage>(), Array.Empty<AudioUsage>());

    public AudioSnapshot(IReadOnlyList<AudioUsage> speakers, IReadOnlyList<AudioUsage> microphones)
    {
        Speakers = speakers;
        Microphones = microphones;
    }

    public IReadOnlyList<AudioUsage> Speakers { get; }
    public IReadOnlyList<AudioUsage> Microphones { get; }
}

/// <summary>
/// 通过 Core Audio 会话枚举，读取所有活动输出/输入设备上处于 Active 状态的会话。
/// 只读取会话元数据与峰值表，不采集任何音频内容。
///
/// 性能取舍：会话列表（设备枚举 + 会话实例）每 <see cref="RefreshIntervalMs"/> 刷新一次并缓存会话控制器；
/// 其余轮询只对缓存的控制器的状态和峰值表做轻量读取，新启动/停止的程序最迟在一个刷新周期内出现或消失。
/// 实例应在同一个 MTA 线程上创建、轮询和释放。
/// </summary>
internal sealed class AudioSessionProbe : IDisposable
{
    private const int RefreshIntervalMs = 400;

    private readonly IMMDeviceEnumerator? _enumerator;
    private readonly Dictionary<string, DeviceSession> _devices = new(StringComparer.OrdinalIgnoreCase);
    private long _lastRefreshTick;
    private bool _refreshedOnce;

    /// <summary>最近一次 <see cref="Capture"/> 是否刷新了会话列表（诊断与基准测试用）。</summary>
    internal bool LastCaptureRefreshed { get; private set; }

    private sealed class DeviceSession
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public required AudioFlow Flow { get; init; }
        public required IAudioSessionManager2 Manager { get; init; }
        public List<SessionEntry> Sessions { get; set; } = new();
    }

    private sealed class SessionEntry
    {
        public required string InstanceId { get; init; }
        public required IAudioSessionControl2 Control { get; init; }
        public IAudioMeterInformation? Meter { get; init; }
        public uint Pid { get; init; }
        public string? ExePath { get; private set; }
        public string? FallbackName { get; private set; }
        public bool IdentityResolved { get; private set; }
        public AppIdentity? Identity { get; private set; }

        /// <summary>进程路径与显示信息只在会话首次变为活动时解析一次。</summary>
        public AppIdentity ResolveIdentity()
        {
            if (Identity is not null) return Identity;

            if (!IdentityResolved)
            {
                IdentityResolved = true;
                ExePath = NativeMethods.TryGetProcessPath(Pid);
                if (ExePath is null) FallbackName = NativeMethods.TryGetProcessName(Pid);
            }

            Identity = AppIdentityResolver.Resolve(ExePath, Pid, FallbackName);
            return Identity;
        }
    }

    public AudioSessionProbe()
    {
        try
        {
            _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        }
        catch
        {
            _enumerator = null;
        }
    }

    public AudioSnapshot Capture()
    {
        if (_enumerator is null) return AudioSnapshot.Empty;

        long now = Environment.TickCount64;
        bool refresh = !_refreshedOnce || now - _lastRefreshTick >= RefreshIntervalMs;
        LastCaptureRefreshed = refresh;
        if (refresh)
        {
            _refreshedOnce = true;
            _lastRefreshTick = now;
        }

        var speakers = new Dictionary<string, AudioUsage>(StringComparer.OrdinalIgnoreCase);
        var microphones = new Dictionary<string, AudioUsage>(StringComparer.OrdinalIgnoreCase);
        uint ownPid = (uint)Environment.ProcessId;

        if (refresh)
        {
            var alive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var flow in new[] { AudioFlow.Render, AudioFlow.Capture })
            {
                int hr = _enumerator.EnumAudioEndpoints(
                    flow == AudioFlow.Render ? EDataFlow.Render : EDataFlow.Capture,
                    AudioConstants.DeviceStateActive,
                    out var collection);
                if (hr < 0 || collection is null) continue;

                try
                {
                    if (collection.GetCount(out uint count) < 0) continue;
                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice? device = null;
                        try
                        {
                            if (collection.Item(i, out device) < 0 || device is null) continue;
                            if (device.GetId(out string? deviceId) < 0 || string.IsNullOrEmpty(deviceId)) continue;
                            if (!alive.Add(deviceId)) continue;

                            if (!_devices.TryGetValue(deviceId, out var entry))
                            {
                                entry = TryActivate(device, deviceId, flow);
                                if (entry is null) continue;
                                _devices[deviceId] = entry;
                            }

                            RefreshSessions(entry);
                        }
                        catch
                        {
                            // 单个设备异常不影响其他设备
                        }
                        finally
                        {
                            if (device is not null) SafeRelease(device);
                        }
                    }
                }
                finally
                {
                    SafeRelease(collection);
                }
            }

            if (_devices.Count > alive.Count)
            {
                foreach (string stale in _devices.Keys.Where(id => !alive.Contains(id)).ToList())
                    RemoveDevice(stale);
            }
        }

        // 读取每个已缓存会话的当前状态；活跃的再读峰值
        foreach (var device in _devices.Values)
        {
            foreach (var session in device.Sessions)
            {
                try
                {
                    if (session.Control.GetState(out AudioSessionState state) < 0 || state != AudioSessionState.Active) continue;

                    uint pid = session.Pid;
                    if (pid == 0 || pid == 4 || pid == ownPid) continue;

                    float peak = 0f;
                    session.Meter?.GetPeakValue(out peak);

                    var identity = session.ResolveIdentity();
                    string key = (string.IsNullOrEmpty(session.ExePath) ? $"pid:{pid}" : session.ExePath) + "|" + device.Id;
                    bool render = device.Flow == AudioFlow.Render;
                    var target = render ? speakers : microphones;

                    if (target.TryGetValue(key, out var existing))
                    {
                        if (peak > existing.Peak) target[key] = existing with { Peak = peak };
                        continue;
                    }

                    target[key] = new AudioUsage
                    {
                        Flow = device.Flow,
                        Pid = pid,
                        ExePath = session.ExePath,
                        DisplayName = identity.DisplayName,
                        Icon = identity.Icon,
                        DeviceId = device.Id,
                        DeviceName = device.Name,
                        Peak = peak,
                    };
                }
                catch
                {
                    // 单个会话读取失败时跳过
                }
            }
        }

        return new AudioSnapshot(Sort(speakers.Values), Sort(microphones.Values));
    }

    private static DeviceSession? TryActivate(IMMDevice device, string deviceId, AudioFlow flow)
    {
        string? friendly = ReadDeviceName(device);
        Guid iid = AudioConstants.IidAudioSessionManager2;
        if (device.Activate(ref iid, (uint)ClsCtx.All, IntPtr.Zero, out object? managerObject) < 0 || managerObject is not IAudioSessionManager2 manager)
            return null;

        return new DeviceSession
        {
            Id = deviceId,
            Flow = flow,
            Manager = manager,
            Name = string.IsNullOrWhiteSpace(friendly) ? deviceId : friendly,
        };
    }

    /// <summary>重新枚举设备上的会话：复用仍存在的会话控制器，丢弃已消失的会话。</summary>
    private static void RefreshSessions(DeviceSession device)
    {
        int hr = device.Manager.GetSessionEnumerator(out var enumerator);
        if (hr < 0 || enumerator is null) return;

        try
        {
            if (enumerator.GetCount(out int count) < 0) return;

            var previous = device.Sessions;
            var previousById = new Dictionary<string, SessionEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var old in previous) previousById[old.InstanceId] = old;

            var current = new List<SessionEntry>(count);
            var reused = new HashSet<SessionEntry>();

            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? control = null;
                try
                {
                    if (enumerator.GetSession(i, out control) < 0 || control is null) continue;
                    if (control is not IAudioSessionControl2 control2) continue;

                    string? instanceId = ReadSessionInstanceId(control2);
                    if (string.IsNullOrEmpty(instanceId)) continue;

                    if (previousById.TryGetValue(instanceId, out var cached))
                    {
                        // 同一个会话：继续持有缓存里的控制器；本次 GetSession 返回的接口指针由 RCW 机制管理，不在这里释放
                        if (reused.Add(cached) && !current.Contains(cached)) current.Add(cached);
                        continue;
                    }

                    // 系统声音会话没有对应的应用程序进程
                    if (control2.IsSystemSoundsSession() == 0) continue;
                    if (control2.GetProcessId(out uint pid) < 0) continue;

                    var entry = new SessionEntry
                    {
                        InstanceId = instanceId,
                        Control = control2,
                        Meter = control as IAudioMeterInformation,
                        Pid = pid,
                    };
                    current.Add(entry);
                }
                catch
                {
                    // 单个会话读取失败时跳过
                }
            }

            // 释放不再存在的会话控制器（缓存的 RCW 只有我们持有，可安全释放）
            foreach (var old in previous)
            {
                if (reused.Contains(old)) continue;
                SafeRelease(old.Meter);
                SafeRelease(old.Control);
            }

            device.Sessions = current;
        }
        finally
        {
            SafeRelease(enumerator);
        }
    }

    private static string? ReadSessionInstanceId(IAudioSessionControl2 control)
    {
        if (control.GetSessionInstanceIdentifier(out IntPtr buffer) < 0 || buffer == IntPtr.Zero) return null;
        try
        {
            return Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            Marshal.FreeCoTaskMem(buffer);
        }
    }

    private static string? ReadDeviceName(IMMDevice device)
    {
        if (device.OpenPropertyStore(AudioConstants.StgmRead, out var store) < 0 || store is null) return null;
        try
        {
            string? name = ReadString(store, AudioConstants.DeviceFriendlyName);
            if (string.IsNullOrWhiteSpace(name)) name = ReadString(store, AudioConstants.DeviceInterfaceFriendlyName);
            return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }
        finally
        {
            SafeRelease(store);
        }
    }

    private static string? ReadString(IPropertyStore store, PropertyKey key)
    {
        var localKey = key;
        if (store.GetValue(ref localKey, out PropVariant value) < 0) return null;
        try
        {
            if (value.ValueType == PropVariant.VtLpwstr && value.PointerValue != IntPtr.Zero)
                return Marshal.PtrToStringUni(value.PointerValue);
            return null;
        }
        finally
        {
            CoreAudioInterop.PropVariantClear(ref value);
        }
    }

    private static List<AudioUsage> Sort(IEnumerable<AudioUsage> usages) => usages
        .OrderBy(u => u.DisplayName, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(u => u.DeviceName, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    private void RemoveDevice(string deviceId)
    {
        if (!_devices.Remove(deviceId, out var entry)) return;
        foreach (var session in entry.Sessions)
        {
            SafeRelease(session.Meter);
            SafeRelease(session.Control);
        }
        entry.Sessions.Clear();
        SafeRelease(entry.Manager);
    }

    private static void SafeRelease(object? comObject)
    {
        if (comObject is null) return;
        try
        {
            if (Marshal.IsComObject(comObject)) Marshal.FinalReleaseComObject(comObject);
        }
        catch
        {
            // 释放失败交给 GC 兜底
        }
    }

    public void Dispose()
    {
        foreach (string id in _devices.Keys.ToList()) RemoveDevice(id);
        SafeRelease(_enumerator);
    }
}
