using System.Windows.Threading;

namespace DlzTools.Host.Services;

/// <summary>模块访问宿主能力的桥接接口，便于测试替换。</summary>
public interface IHostBridge
{
    Dispatcher Dispatcher { get; }
    void ShowMainWindow();
    void Notify(string title, string message);
}

public sealed class HostBridge(Dispatcher dispatcher, Action showMainWindow, Action<string, string> notify) : IHostBridge
{
    public Dispatcher Dispatcher { get; } = dispatcher;
    public void ShowMainWindow() => showMainWindow();
    public void Notify(string title, string message) => notify(title, message);
}
