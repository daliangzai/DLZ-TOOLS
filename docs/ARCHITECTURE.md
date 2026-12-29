# DLZ-TOOLS 架构与模块开发指南

## 设计目标

| 目标 | 落地方式 |
| --- | --- |
| 模块化 | 模块是独立类库 + `module.json` 清单，宿主只依赖契约程序集 `DlzTools.Core`，对模块实现零引用 |
| 功能简洁 | 每个模块只做一件事；宿主只提供最小必要能力（日志、设置、热键、通知、主窗口） |
| 性能占用小 | 未启用的模块不加载程序集；模块界面首次显示时才创建；日志每次写完即刷新、按大小轮转；无后台轮询，只在事件（热键、点击）时工作 |
| 高鲁棒性 | 模块在独立的可回收 `AssemblyLoadContext` 中加载；加载/初始化/界面创建/停用/热键回调全部有异常兜底；设置原子写入；全局异常处理；单实例 |

## 总体结构

```
DLZ-TOOLS.exe (DlzTools.Host)
├─ App                         启动流程、单实例、全局异常兜底、退出清理
├─ Views/MainWindow + ViewModels
│   ├─ MainViewModel           模块列表、当前选中项、状态栏
│   └─ ModuleItemViewModel     某个模块的启用开关、状态与页面内容
├─ Services
│   ├─ ModuleManager           发现模块、启停、隔离加载、错误状态
│   ├─ ModuleLoadContext       每模块独立的可回收 AssemblyLoadContext
│   ├─ ModuleContext           传给模块的宿主能力实现（日志/设置/热键/通知）
│   ├─ SettingsStore           settings.json 读写（原子写入、损坏恢复）
│   ├─ HotkeyService           RegisterHotKey 消息窗口与回调分发
│   ├─ TrayService             托盘图标、菜单、气泡通知
│   ├─ SingleInstance          命名 Mutex + 命名事件唤醒已有实例
│   └─ LogService              文件日志、大小轮转
│
├─ modules/<模块目录>/module.json + 模块程序集
│   ├─ DlzTools.Modules.QuickNote   参考模块：全局热键 + 窗口 + 防抖保存 + 降级
│   ├─ DlzTools.Modules.KeepAwake   参考模块 + P/Invoke + 属性通知到界面 + 退出恢复
│   └─ DlzTools.Modules.AudioMonitor 手工 COM 互操作（Core Audio 会话枚举）+ 悬浮窗 + MTA 后台轮询
│
└─ DlzTools.Core（共享契约）
    ├─ IToolModule
    ├─ IModuleContext / IModuleLog
    └─ ModuleManifest / ModuleState
```

模块加载时，`DlzTools.Core` 始终回落到宿主默认加载上下文，保证 `IToolModule` 等类型在宿主和模块之间是同一个类型；模块目录里的其他私有依赖从模块自己的目录解析。

## 模块生命周期

```
发现(Discover)          读取 modules/*/module.json，只建卡片，不加载程序集
   │
启用(Enable)            创建可回收加载上下文 → 加载程序集 → 实例化入口类型
   │                     → 创建 ModuleContext → 调用 Initialize(context)
   │                        ├─ 成功：Running，写入 enabled=true
   │                        └─ 异常：清理半成品并卸载上下文，Faulted，
   │                               记录错误，enabled 回退为 false
显示页面(GetView)        首次选中该模块时调用 CreateView()，结果缓存；返回 null 或异常
   │                     时界面显示「后台运行中」占位，模块保持运行
停用 / 退出(Disable)     调用模块 Dispose() → 回收上下文（注销残留热键）→ 卸载加载上下文
```

- `Initialize` 与 `CreateView` 都在 UI 线程调用。
- 模块状态：`Disabled`（未加载）、`Running`（已初始化）、`Faulted`（加载/初始化失败，可再次点开关重试）。
- 停用后再次启用会重新加载程序集、重新调用 `Initialize`，模块不应依赖静态状态跨启停保留数据；需要持久化的内容放进模块设置。

## 核心契约（DlzTools.Core）

```csharp
public interface IToolModule : IDisposable
{
    void Initialize(IModuleContext context); // UI 线程，必须快速返回
    FrameworkElement? CreateView();          // UI 线程，可返回 null 表示纯后台模块，每个运行周期最多调用一次
}

public interface IModuleContext
{
    string ModuleId { get; }
    IModuleLog Log { get; }
    Dispatcher Dispatcher { get; }
    T GetSettings<T>() where T : new();      // 没有保存过或格式错误时返回 new T()
    void SaveSettings<T>(T settings);        // 线程安全，原子写入
    IDisposable RegisterHotkey(ModifierKeys modifiers, Key key, Action callback); // 被占用时抛 InvalidOperationException
    void Notify(string title, string message); // 托盘气泡
    void ShowMainWindow();
}
```

模块通过 `IModuleContext` 使用宿主能力，不直接引用宿主程序集。`RegisterHotkey` 返回的对象可主动 `Dispose` 注销；模块未主动释放的热键会在停用时由 `ModuleContext.Dispose()` 统一注销。

## 宿主服务职责

| 服务 | 职责 | 关键细节 |
| --- | --- | --- |
| `ModuleManager` | 模块发现与启停 | 清单校验（Id 格式、必填字段、程序集路径不能越出模块目录）；重复 Id 跳过；初始化超过 250 ms 记警告；`ShutdownAll` 在退出时停用全部模块且不改写启用状态 |
| `ModuleLoadContext` | 每模块加载隔离 | `isCollectible: true`；`DlzTools.Core` 返回 null 交给默认上下文；其余依赖交给 `AssemblyDependencyResolver` 从模块目录解析 |
| `SettingsStore` | 设置持久化 | 先写 `settings.json.tmp` 再 `File.Move(..., overwrite: true)`；JSON 解析失败备份为 `.corrupt` 并使用默认设置 |
| `HotkeyService` | 全局热键 | 创建 `HWND_MESSAGE` 消息窗口；`MOD_NOREPEAT`；回调通过 `Dispatcher.InvokeAsync` 回到 UI 线程并捕获异常；注销在 UI 线程执行 |
| `TrayService` | 托盘 | WinForms `NotifyIcon`；图标取自已嵌入 exe 的应用图标；通知文本裁剪到系统限制内 |
| `SingleInstance` | 单实例 | `Local\DLZ-TOOLS.SingleInstance` Mutex + `Local\DLZ-TOOLS.ShowMainWindow` 事件；后台线程监听事件，收到后由 UI 线程把窗口带到前台 |
| `LogService` | 日志 | 追加写、`AutoFlush`；单文件超过 2 MB 轮转到 `dlz-tools.log.old`；写入失败静默忽略，不影响业务 |

## module.json 字段

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `id` | 是 | 唯一标识，仅允许小写字母、数字、`-`、`_`，用于设置键与日志 |
| `name` | 是 | 界面显示名称 |
| `description` | 否 | 一句话说明，显示在列表与详情头部 |
| `version` | 否 | 模块版本，默认 `0.1.0` |
| `assembly` | 是 | 入口程序集文件名，相对模块目录；不允许指向模块目录之外 |
| `entryType` | 是 | 实现 `IToolModule` 的完整类型名 |
| `author` | 否 | 作者 |
| `defaultEnabled` | 否 | 从未设置过启用状态时是否默认启用，默认 `false` |

清单支持注释与尾随逗号，属性名不区分大小写。

## 设置与日志

`%LOCALAPPDATA%\DLZ-TOOLS\settings.json`：

```json
{
  "version": 1,
  "modules": {
    "quick-note": {
      "enabled": true,
      "settings": { "text": "便签内容" }
    },
    "keep-awake": {
      "enabled": false,
      "settings": { "keepDisplayOn": true }
    }
  }
}
```

- `enabled` 为 `null` 或缺失时使用模块清单的 `defaultEnabled`。
- 每个模块的 `settings` 由模块自己定义类型，宿主按 `camelCase` 序列化、反序列化时不区分大小写；解析失败只用默认值并记录错误，不影响其他模块。
- 模块停用后设置保留，再次启用可继续读取。

日志 `%LOCALAPPDATA%\DLZ-TOOLS\logs\dlz-tools.log` 每行格式：

```
2026-12-24 22:57:51.968 [INFO ] [quick-note] 快捷便签已就绪
```

## 故障模型

| 场景 | 宿主行为 |
| --- | --- |
| `module.json` 缺失或 JSON 无效、缺少必填字段、Id 不合法 | 记录 WARN，跳过该目录，继续发现其他模块 |
| 清单中的 `assembly` 路径越出模块目录 | 启用失败，模块进入 `Faulted` |
| 程序集缺失、入口类型找不到、未实现 `IToolModule` | 启用失败，清理现场并卸载加载上下文，`Faulted`，`enabled` 回退为 `false` |
| `Initialize` 抛异常（参考测试：模拟初始化失败） | 同上；`Dispose` 与上下文清理各自独立兜底；其他模块继续工作 |
| `CreateView` 抛异常 | 记录 ERROR，界面显示「后台运行中」占位，模块保持运行 |
| 模块 `Dispose` 抛异常 | 记录 ERROR，继续释放上下文并卸载 |
| 全局热键已被占用 | `RegisterHotkey` 抛 `InvalidOperationException`，由模块决定降级（两个参考模块都选择继续可用并记录 WARN） |
| 热键回调抛异常 | 记录 ERROR，宿主继续运行 |
| UI 线程未处理异常 | 记录 ERROR，标记已处理，继续运行 |
| 后台任务未观察异常 | 记录 ERROR，`SetObserved()` |
| 应用域未处理异常 | 尽量写入日志（进程可能被运行时终止） |
| `settings.json` 损坏 | 备份为 `settings.json.corrupt`，使用默认设置启动 |

## 性能取舍

- **不启用就不加载**：启动只读清单；`quick-note` 这类默认启用模块只在 `StartEnabledModules` 时加载。
- **界面懒创建**：`CreateView` 在首次查看该模块页面时才调用；`QuickNote` 的便签窗口在第一次按热键或点击按钮时才创建。
- **按需轮询**：模块空闲时没有计时器；`QuickNote` 的 `DispatcherTimer` 只在输入后启动 700 ms 防抖并随即停止；`AudioMonitor` 的后台轮询线程只在悬浮窗可见且未最小化时运行，隐藏、最小化或停用模块即停止。
- **启动耗时**：`ModuleManager` 对 `Initialize` 计时，超过 250 ms 写警告，提醒作者把初始化保持在轻量级。
- **实测参考**（Release 发布版，主窗口打开，快捷便签运行）：工作集约 138 MB，私有内存约 80 MB，启动 CPU 累计约 0.8 秒，空闲时无持续 CPU 占用。

## 新增模块

以新增一个 `my-tool` 模块为例：

### 1. 创建项目

`modules/DlzTools.Modules.MyTool/DlzTools.Modules.MyTool.csproj`：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <RootNamespace>DlzTools.Modules.MyTool</RootNamespace>
    <AssemblyName>DlzTools.Modules.MyTool</AssemblyName>
    <OutputPath>$(RepoRoot)artifacts\modules\$(MSBuildProjectName)\</OutputPath>
    <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
    <AppendRuntimeIdentifierToOutputPath>false</AppendRuntimeIdentifierToOutputPath>
  </PropertyGroup>

  <ItemGroup>
    <ProjectReference Include="..\..\src\DlzTools.Core\DlzTools.Core.csproj">
      <Private>false</Private>
      <ExcludeAssets>runtime</ExcludeAssets>
    </ProjectReference>
  </ItemGroup>

  <ItemGroup>
    <None Update="module.json" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
</Project>
```

`OutputPath` 让模块产物统一落到仓库根下 `artifacts\modules\<项目名>\`；`Private=false` 保证不把 `DlzTools.Core.dll` 复制进模块目录，避免契约程序集出现两份。

### 2. 编写 module.json

```json
{
  "id": "my-tool",
  "name": "我的工具",
  "description": "一句话说明这个模块做什么。",
  "version": "0.1.0",
  "assembly": "DlzTools.Modules.MyTool.dll",
  "entryType": "DlzTools.Modules.MyTool.MyToolModule",
  "author": "DLZ",
  "defaultEnabled": false
}
```

### 3. 实现入口类

```csharp
using System.Windows;
using DlzTools.Core;

namespace DlzTools.Modules.MyTool;

public sealed class MyToolModule : IToolModule
{
    private IModuleContext? _context;

    public void Initialize(IModuleContext context)
    {
        _context = context;
        // 读取设置、注册热键或初始化轻量状态；热键冲突等可降级的情况自行 catch 并 Log.Warn
    }

    public FrameworkElement? CreateView() => new MyToolView(_context!);

    public void Dispose()
    {
        // 释放窗口、计时器、系统状态等；热键注册对象由宿主兜底注销
        _context = null;
    }
}
```

设置类只要是一个可 JSON 序列化的普通类：

```csharp
public sealed class MyToolSettings
{
    public bool SomeOption { get; set; } = true;
}

// 读取 / 保存
var settings = context.GetSettings<MyToolSettings>();
settings.SomeOption = false;
context.SaveSettings(settings);   // 每次保存都会原子写盘，适合低频设置；高频输入请先做防抖
```

### 4. 注册到宿主构建与解决方案

在 `src/DlzTools.Host/DlzTools.Host.csproj` 的 `ItemGroup` 里追加（只保证构建顺序，不引用模块程序集）：

```xml
<ProjectReference Include="..\..\modules\DlzTools.Modules.MyTool\DlzTools.Modules.MyTool.csproj"
                  ReferenceOutputAssembly="false" Private="false" />
```

然后执行 `dotnet sln DLZ-Tools.sln add modules\DlzTools.Modules.MyTool\DlzTools.Modules.MyTool.csproj`。

构建宿主时，`CopyModulesToOutput` 目标会把 `artifacts\modules\**` 复制到输出目录的 `modules\` 下（发布时由 `CopyModulesToPublish` 复制到发布目录）。新增模块后无需修改宿主代码，界面会自动出现卡片。

### 5. 模块编写约定

- `Initialize` 保持快速：不等待网络、不读大文件、不做长睡眠；耗时工作放到模块首次使用时或后台线程，并自行处理异常。
- UI 操作用 `context.Dispatcher` / 在 UI 线程调用；热键回调与 `Initialize`、`CreateView` 都已在 UI 线程。
- 停用时把系统级副作用恢复原状（参考 `KeepAwakeModule.Dispose` 调用 `SetThreadExecutionState(ES_CONTINUOUS)`）。
- 可选能力失败时降级而不是整体失败（参考两个模块对热键冲突的处理）。
- 私有依赖如果要随模块发布，请把对应 DLL 一并放到模块目录；框架自带的程序集直接使用即可。
- 模块运行在宿主进程内，是可信扩展，不是安全沙箱。

## 已知边界

- **已停用模块的卸载是尽力而为**：可回收 `AssemblyLoadContext` 的卸载依赖 GC 完成；WPF 内部缓存可能让程序集延迟释放。界面、窗口、热键和静态事件订阅在 `Dispose` 里主动断开后，下一次 GC 即可回收。
- **进程内隔离的边界**：`try/catch` 能兜住托管异常；`AccessViolationException`、`StackOverflowException` 这类损坏进程状态的错误会终止宿主。需要运行不可信或高风险模块时，后续可以增加独立进程托管模式。
- **发布形态**：当前发布脚本产物是 framework-dependent，目标机器需要安装 .NET 10 Desktop Runtime；自包含发布、安装包与自动更新尚未接入。
- **界面主题**：目前只有浅色主题，跟随系统深浅色与 Mica 背景尚未实现。
- **测试**：目前通过 `--smoke-test`、真实启动截图和故障注入（损坏清单、初始化抛异常的测试模块）验证；还没有自动化单元测试项目。
