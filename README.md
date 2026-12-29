# DLZ-TOOLS

模块化、轻量、高鲁棒的 Windows 个人工具箱，定位类似 PowerToys：常驻托盘，每个功能是一个可独立启停、独立加载的模块。

当前版本 `0.1.1` 附带 2 个参考模块（快捷便签、防休眠）和 1 个音频占用监视模块，用来演示和验证整套模块机制。

![主界面](docs/assets/main-window.png)

## 特性

- **按需加载**：未启用的模块只读取 `module.json` 展示卡片，不把程序集载入内存；启用时才在独立、可回收的 `AssemblyLoadContext` 中加载。
- **故障隔离**：清单损坏自动跳过并记录；某个模块加载或初始化失败时只标记该模块为「加载失败」，自动把启用状态回退为停用，其他模块照常运行。
- **优雅降级**：全局热键被占用时模块继续可用（界面内仍可手动操作），退出、停用、注销时自动释放热键并恢复系统状态（如防休眠的电源策略）。
- **健壮的数据存储**：设置原子写入（临时文件 + 替换），文件损坏时备份为 `.corrupt` 并回到默认值；日志超过 2 MB 自动轮转。
- **完整的宿主能力**：系统托盘、单实例唤醒、全局热键、模块设置、托盘通知、全局异常兜底、UI 线程异常不让主程序崩溃。
- **统一生命周期**：`Initialize → CreateView（懒创建）→ Dispose`，全部由宿主兜底清理。

## 技术栈

- C# / .NET 10（`net10.0-windows`）
- WPF（主界面与模块界面）+ WinForms `NotifyIcon`（仅用于托盘图标）
- 零第三方 NuGet 依赖，全部使用系统自带类库

## 目录结构

```
DLZ-TOOLS/
├─ DLZ-Tools.sln
├─ Directory.Build.props
├─ src/
│  ├─ DlzTools.Core/              # 契约层：IToolModule、IModuleContext、ModuleManifest
│  └─ DlzTools.Host/              # 宿主：WPF 外壳、模块管理器、托盘、热键、设置、日志
│     ├─ Services/
│     ├─ ViewModels/
│     ├─ Views/
│     ├─ Resources/Styles.xaml
│     └─ Assets/dlz.ico
├─ modules/
│  ├─ DlzTools.Modules.QuickNote/     # 参考模块：快捷便签（默认启用）
│  ├─ DlzTools.Modules.KeepAwake/     # 参考模块：防休眠（默认停用）
│  └─ DlzTools.Modules.AudioMonitor/  # 音频占用监视：悬浮窗实时列出占用扬声器 / 麦克风的程序（默认启用）
├─ docs/
│  ├─ ARCHITECTURE.md             # 架构、生命周期、扩展模块指南
│  └─ assets/main-window.png
├─ artifacts/                     # 构建时模块输出（自动生成，已忽略）
└─ publish/                       # 发布输出（自动生成，已忽略）
```

## 快速开始

环境：Windows 10 1809+ / Windows 11，.NET 10 SDK（构建）；运行发布版需要 .NET 10 Desktop Runtime。

也可以直接从 GitHub Releases 下载 `DLZ-TOOLS-v0.1.1-win-x64.zip`，解压后运行其中的 `DLZ-TOOLS.exe`。

```powershell
# 还原 + 调试构建
dotnet build DLZ-Tools.sln -c Debug

# 直接运行（构建时会自动把模块复制到输出目录的 modules\ 下）
dotnet run --project src\DlzTools.Host\DlzTools.Host.csproj

# 发布（framework-dependent，产物在 publish\win-x64）
dotnet publish src\DlzTools.Host\DlzTools.Host.csproj -c Release -o publish\win-x64
.\publish\win-x64\DLZ-TOOLS.exe

# 冒烟测试：不显示主窗口，启动 → 初始化模块 → 约 1.2 秒后自动退出，结果写入日志
.\publish\win-x64\DLZ-TOOLS.exe --smoke-test
```

## 使用说明

- 主窗口右上角或左侧列表里的胶囊开关用于启用 / 停用模块。
- 点击窗口关闭按钮会最小化到系统托盘；双击托盘图标重新打开，右键托盘图标选择「退出」完全退出。
- 重复启动 `DLZ-TOOLS.exe` 不会产生第二个进程，而是唤醒已有实例的主窗口。

### 内置模块

| 模块 | Id | 默认 | 说明 |
| --- | --- | --- | --- |
| 快捷便签 | `quick-note` | 启用 | `Ctrl+Alt+N` 唤出 / 隐藏便签窗口，输入停止约 0.7 秒自动保存 |
| 防休眠 | `keep-awake` | 停用 | `Ctrl+Alt+K` 切换阻止系统睡眠，可选同时保持屏幕常亮 |
| 音频占用监视 | `audio-monitor` | 启用 | 悬浮窗上半部分列出占用扬声器的程序、下半部分列出占用麦克风的程序，每行含程序图标、名称、设备名与响度条；标题栏带置顶与最小化按钮；可在模块页隐藏 / 显示悬浮窗、调整不透明度、置顶与停止后保留时长 |

关于音频占用监视：
- 数据来自 Windows Core Audio 会话枚举，只读取程序会话的状态与峰值表，不采集任何音频内容。判断「占用」的依据是程序的音频会话处于 `Active` 状态。
- 悬浮窗可见时每 90 ms 刷新一次峰值，会话列表每 400 ms 刷新一次（新启动的程序最迟约 0.4 秒出现）；隐藏悬浮窗或最小化到任务栏后轮询完全停止，还原或重新显示后恢复。
- 程序停止播放或录音后，对应行默认继续保留 10 秒再消失，期间响度条平滑回落到空；保留时长可在模块页用「停止后保留」滑块配置（0–60 秒，默认 10 秒），设为 0 即立即消失。
- 标题栏右侧依次是置顶开关（图钉按钮，切换后同步更新模块页的「悬浮窗始终置顶」）、最小化（最小化到任务栏，可从任务栏还原）与隐藏按钮。
- 麦克风响度条只反映程序采集到的音量，麦克风被系统静音或物理静音时会保持空条，但程序行仍会显示。
- 只通过旧版 `waveIn` 接口录音、会话停留在 `Inactive` 的程序不会列出（本机用 `waveIn` 写的测试程序即如此）；通过 WASAPI 采集的程序（会议软件、浏览器、OBS 等现代程序）可以正常识别。

### 数据位置

| 内容 | 路径 |
| --- | --- |
| 设置 | `%LOCALAPPDATA%\DLZ-TOOLS\settings.json` |
| 日志 | `%LOCALAPPDATA%\DLZ-TOOLS\logs\dlz-tools.log`（轮转文件 `dlz-tools.log.old`） |
| 模块 | `<程序目录>\modules\<模块目录>\`，每个模块目录含 `module.json` |

## 新增模块

详细步骤、清单字段说明和示例见 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md#新增模块)。核心流程：

1. 在 `modules/` 下新建类库项目（`net10.0-windows`、`UseWPF=true`），引用 `DlzTools.Core` 并设置 `Private=false`。
2. 实现 `IToolModule`（`Initialize`、`CreateView`、`Dispose`）。
3. 添加 `module.json`，并在宿主 `DlzTools.Host.csproj` 里加一条 `ProjectReference`（`ReferenceOutputAssembly="false"`）。
4. 编译运行，模块自动出现在左侧列表。

## 后续方向（备选）

- 命令面板 / 快速启动（全局搜索模块与动作）
- 常用小工具模块：窗口置顶、批量重命名、剪贴板历史、截图与贴图、颜色拾取
- 外观：深色主题跟随系统、Mica 背景、模块排序与分组
- 分发：自包含发布、安装包、自动更新
- 更强的模块隔离：高风险模块改为独立进程托管

## 文档

- [架构与模块开发指南](docs/ARCHITECTURE.md)
