using System.Windows;

namespace DlzTools.Core;

/// <summary>
/// 所有 DLZ-TOOLS 模块实现的契约。
/// 宿主负责发现模块、隔离加载、异常兜底；模块只关心自己的功能。
/// </summary>
public interface IToolModule : IDisposable
{
    /// <summary>
    /// 在 UI 线程调用。必须快速返回，不要阻塞或做耗时 IO。
    /// 抛出的异常会被宿主捕获，模块标记为加载失败，不影响宿主和其他模块。
    /// </summary>
    void Initialize(IModuleContext context);

    /// <summary>
    /// 返回模块页面里显示的内容，可为 null（表示纯后台模块）。
    /// 仅在 UI 线程调用，每个运行周期最多调用一次。
    /// </summary>
    FrameworkElement? CreateView();
}
