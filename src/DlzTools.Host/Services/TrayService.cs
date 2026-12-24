using System.Drawing;
using System.Windows.Forms;

namespace DlzTools.Host.Services;

/// <summary>系统托盘图标与通知。必须在 UI 线程创建和调用。</summary>
public sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly LogService _log;
    private bool _disposed;

    public event Action? ShowRequested;
    public event Action? ExitRequested;

    public TrayService(LogService log)
    {
        _log = log;
        _icon = new NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = AppPaths.AppName,
            Visible = true,
            ContextMenuStrip = BuildMenu(),
        };
        _icon.DoubleClick += (_, _) => ShowRequested?.Invoke();
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开 DLZ-TOOLS", null, (_, _) => ShowRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitRequested?.Invoke());
        return menu;
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                var icon = Icon.ExtractAssociatedIcon(exe);
                if (icon is not null) return icon;
            }
        }
        catch
        {
            // 退回系统图标
        }
        return SystemIcons.Application;
    }

    /// <summary>显示气泡通知；内容过长时由系统截断，这里先做安全裁剪。</summary>
    public void Notify(string title, string message)
    {
        if (_disposed) return;
        try
        {
            var t = title.Length > 60 ? title[..60] : title;
            var m = message.Length > 250 ? message[..250] + "…" : message;
            _icon.ShowBalloonTip(3500, t, m, ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            _log.Error("显示托盘通知失败", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _icon.Visible = false;
            _icon.ContextMenuStrip?.Dispose();
            _icon.Dispose();
        }
        catch (Exception ex)
        {
            _log.Error("释放托盘图标失败", ex);
        }
    }
}
