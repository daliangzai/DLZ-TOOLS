using System.Windows.Input;
using System.Windows.Threading;

namespace DlzTools.Core;

/// <summary>模块专属日志接口，写入宿主统一日志文件。</summary>
public interface IModuleLog
{
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? exception = null);
}

/// <summary>宿主提供给模块的能力集合。模块停用时，宿主会回收热键等资源。</summary>
public interface IModuleContext
{
    /// <summary>当前模块的清单 Id。</summary>
    string ModuleId { get; }

    IModuleLog Log { get; }

    /// <summary>UI 调度器，模块创建窗口、更新界面时使用。</summary>
    Dispatcher Dispatcher { get; }

    /// <summary>读取本模块设置；没有保存过或数据损坏时返回默认实例。</summary>
    T GetSettings<T>() where T : new();

    /// <summary>保存本模块设置（线程安全，原子写入）。</summary>
    void SaveSettings<T>(T settings);

    /// <summary>
    /// 注册全局热键。返回的对象 Dispose 后注销；模块停用时宿主也会自动注销。
    /// 热键被占用时抛出 InvalidOperationException，模块可自行降级。
    /// </summary>
    IDisposable RegisterHotkey(ModifierKeys modifiers, Key key, Action callback);

    /// <summary>通过系统托盘气泡显示通知（不打断当前输入）。</summary>
    void Notify(string title, string message);

    /// <summary>把主窗口带到前台。</summary>
    void ShowMainWindow();
}
