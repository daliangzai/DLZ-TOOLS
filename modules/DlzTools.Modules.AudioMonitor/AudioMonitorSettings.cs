namespace DlzTools.Modules.AudioMonitor;

/// <summary>模块私有设置，由宿主保存在 settings.json 的 modules.audio-monitor.settings 下。</summary>
public sealed class AudioMonitorSettings
{
    /// <summary>悬浮窗是否置顶显示。</summary>
    public bool Topmost { get; set; } = true;

    /// <summary>悬浮窗不透明度（0.4 ~ 1.0）。</summary>
    public double Opacity { get; set; } = 1.0;

    /// <summary>程序停止发声后，仍在悬浮窗中保留多少秒再消失（0 ~ 60）。</summary>
    public int LingerSeconds { get; set; } = 10;

    /// <summary>悬浮窗是否处于显示状态；隐藏后下次启动不再自动弹出。</summary>
    public bool WindowVisible { get; set; } = true;

    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = 452;
    public double Height { get; set; } = 440;
}
