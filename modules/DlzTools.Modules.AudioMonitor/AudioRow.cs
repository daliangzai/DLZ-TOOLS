using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace DlzTools.Modules.AudioMonitor;

/// <summary>悬浮窗中的一行：程序图标、名称、占用设备名与响度（0..1）。</summary>
internal sealed class AudioRow : INotifyPropertyChanged
{
    private double _level;

    public AudioRow(AudioUsage usage)
    {
        Key = usage.RowKey;
        Name = usage.DisplayName;
        DeviceName = usage.DeviceName;
        Icon = usage.Icon;
        ToolTipText = BuildToolTip(usage);
        LastSeenTick = Environment.TickCount64;
    }

    public string Key { get; }
    public string Name { get; }
    public string DeviceName { get; }
    public ImageSource? Icon { get; }
    public string ToolTipText { get; }

    /// <summary>最近一次仍在占用列表中的时刻（<see cref="Environment.TickCount64"/>），用于停止发声后的保留倒计时。</summary>
    public long LastSeenTick { get; private set; }

    public double Level
    {
        get => _level;
        private set
        {
            if (Math.Abs(_level - value) < 0.0005) return;
            _level = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Level)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>输入会话峰值（0..1 线性），换算到 dB 刻度并按帧衰减，得到平滑的响度条；同时刷新“最近仍占用”时间。</summary>
    public void FeedPeak(float peak, long nowTick)
    {
        LastSeenTick = nowTick;
        ApplyTarget(MapPeak(peak));
    }

    /// <summary>程序已不在占用列表中，但行仍在保留期内：响度条继续向 0 回落。</summary>
    public void Decay() => ApplyTarget(0.0);

    private void ApplyTarget(double target)
    {
        double current = _level;
        // 上升即时跟随，回落按帧衰减，避免响度条抖动
        double next = target >= current ? target : Math.Max(0.0, current * 0.84 - 0.006);
        Level = next;
    }

    /// <summary>满格对应的 dBFS 上限；比 0 dBFS 多留 12 dB 余量，正常音量不会轻易顶满。</summary>
    internal const double CeilingDb = 12.0;

    /// <summary>响度条底部的 dBFS；低于它的峰值显示为空条。</summary>
    internal const double FloorDb = -60.0;

    internal static double MapPeak(float peak)
    {
        if (peak <= 0.00002f) return 0.0;
        // 以 dBFS 映射：-60 dB → 0，+12 dB（比满刻度高 12 dB）→ 1
        double db = 20.0 * Math.Log10(peak);
        return Math.Clamp((db - FloorDb) / (CeilingDb - FloorDb), 0.0, 1.0);
    }

    private static string BuildToolTip(AudioUsage usage)
    {
        string location = string.IsNullOrEmpty(usage.ExePath) ? "无法读取程序路径" : usage.ExePath;
        return $"{usage.DisplayName}\nPID {usage.Pid}\n{location}\n设备：{usage.DeviceName}";
    }
}
