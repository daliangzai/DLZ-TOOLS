using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using DlzTools.Core;

namespace DlzTools.Host.Services;

/// <summary>一个已发现模块的运行时信息。</summary>
public sealed class ModuleEntry
{
    public required ModuleManifest Manifest { get; init; }
    public required string Directory { get; init; }
    public ModuleState State { get; internal set; } = ModuleState.Disabled;
    public string? Error { get; internal set; }

    internal IToolModule? Instance;
    internal ModuleContext? Context;
    internal ModuleLoadContext? LoadContext;
    internal FrameworkElement? View;
    internal bool ViewCreated;
}

/// <summary>
/// 模块管理器：发现 modules 目录、按需隔离加载、故障隔离、停用回收。
/// 所有方法都应在 UI 线程调用（模块初始化与界面创建依赖 UI 线程亲和性）。
/// </summary>
public sealed class ModuleManager
{
    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9\\-_]*$", RegexOptions.Compiled);

    private readonly string _modulesDirectory;
    private readonly SettingsStore _settings;
    private readonly LogService _log;
    private readonly HotkeyService _hotkeys;
    private readonly IHostBridge _bridge;
    private readonly List<ModuleEntry> _modules = new();
    private readonly Dictionary<string, ModuleEntry> _byId = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ModuleEntry> Modules => _modules;

    public ModuleManager(
        string modulesDirectory,
        SettingsStore settings,
        LogService log,
        HotkeyService hotkeys,
        IHostBridge bridge)
    {
        _modulesDirectory = modulesDirectory;
        _settings = settings;
        _log = log;
        _hotkeys = hotkeys;
        _bridge = bridge;
    }

    /// <summary>扫描 modules 目录，读取各模块清单。只读 module.json，不加载程序集。</summary>
    public void Discover()
    {
        _modules.Clear();
        _byId.Clear();

        if (!System.IO.Directory.Exists(_modulesDirectory))
        {
            _log.Warn($"模块目录不存在：{_modulesDirectory}");
            return;
        }

        IEnumerable<string> directories;
        try
        {
            directories = System.IO.Directory.EnumerateDirectories(_modulesDirectory)
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            _log.Error($"扫描模块目录失败：{_modulesDirectory}", ex);
            return;
        }

        foreach (var dir in directories)
        {
            var manifestPath = Path.Combine(dir, "module.json");
            if (!File.Exists(manifestPath)) continue;

            var manifest = ReadManifest(manifestPath);
            if (manifest is null) continue;

            if (_byId.ContainsKey(manifest.Id))
            {
                _log.Warn($"发现重复的模块 Id「{manifest.Id}」，已跳过：{dir}");
                continue;
            }

            var entry = new ModuleEntry { Manifest = manifest, Directory = dir };
            _modules.Add(entry);
            _byId[manifest.Id] = entry;
            _log.Info($"发现模块：{manifest.Id} ({manifest.Name} v{manifest.Version})");
        }
    }

    /// <summary>按设置（或清单默认值）启用所有应启用的模块。单个模块失败不影响其余模块。</summary>
    public void StartEnabledModules()
    {
        foreach (var entry in _modules.ToList())
        {
            var id = entry.Manifest.Id;
            if (_settings.GetModuleEnabled(id, entry.Manifest.DefaultEnabled))
            {
                Enable(id);
            }
        }
    }

    public bool IsRunning(string id) => _byId.TryGetValue(id, out var entry) && entry.State == ModuleState.Running;

    public void Enable(string id)
    {
        if (!_byId.TryGetValue(id, out var entry)) return;
        if (entry.State == ModuleState.Running) return;

        entry.Error = null;

        string? assemblyPath;
        ModuleLoadContext? loadContext = null;
        IToolModule? instance = null;
        ModuleContext? context = null;

        try
        {
            assemblyPath = ResolveWithin(entry.Directory, entry.Manifest.Assembly);
            if (!File.Exists(assemblyPath))
                throw new FileNotFoundException($"找不到模块程序集：{entry.Manifest.Assembly}", assemblyPath);

            loadContext = new ModuleLoadContext(assemblyPath, id);
            var assembly = loadContext.LoadFromAssemblyPath(assemblyPath);

            var type = assembly.GetType(entry.Manifest.EntryType, throwOnError: false)
                ?? throw new InvalidOperationException($"找不到入口类型：{entry.Manifest.EntryType}");
            if (!typeof(IToolModule).IsAssignableFrom(type))
                throw new InvalidOperationException($"入口类型 {type.FullName} 没有实现 IToolModule");
            if (Activator.CreateInstance(type) is not IToolModule module)
                throw new InvalidOperationException($"无法创建模块实例：{type.FullName}");

            instance = module;
            context = new ModuleContext(entry, _settings, _hotkeys, _bridge, _log);

            var sw = Stopwatch.StartNew();
            module.Initialize(context);
            sw.Stop();
            if (sw.ElapsedMilliseconds > 250)
                _log.Warn($"模块 {id} 的 Initialize 耗时 {sw.ElapsedMilliseconds} ms，初始化应保持轻量");

            entry.Instance = module;
            entry.Context = context;
            entry.LoadContext = loadContext;
            entry.View = null;
            entry.ViewCreated = false;
            entry.State = ModuleState.Running;
            entry.Error = null;

            _settings.SetModuleEnabled(id, true);
            _settings.Save();
            _log.Info($"模块已启用：{id}");
        }
        catch (Exception ex)
        {
            var message = Describe(ex);
            _log.Error($"启用模块失败：{id} — {message}", ex);

            // 回收半成品；每一步单独兜底，避免清理失败掩盖原始错误
            try { instance?.Dispose(); } catch (Exception cleanupEx) { _log.Error($"清理模块 {id} 失败", cleanupEx); }
            try { context?.Dispose(); } catch (Exception cleanupEx) { _log.Error($"清理模块上下文 {id} 失败", cleanupEx); }
            try { loadContext?.Unload(); } catch { }

            entry.State = ModuleState.Faulted;
            entry.Error = message;

            // 记录为停用，避免每次启动重复失败；用户可在界面里重试
            if (_settings.GetModuleEnabled(id, entry.Manifest.DefaultEnabled))
            {
                _settings.SetModuleEnabled(id, false);
                _settings.Save();
            }
        }
    }

    public void Disable(string id)
    {
        if (!_byId.TryGetValue(id, out var entry)) return;
        if (entry.State == ModuleState.Disabled) return;

        if (entry.State == ModuleState.Running)
        {
            ReleaseModule(entry);
            _log.Info($"模块已停用：{id}");
        }

        entry.State = ModuleState.Disabled;
        entry.Error = null;

        if (_settings.GetModuleEnabled(id, entry.Manifest.DefaultEnabled))
        {
            _settings.SetModuleEnabled(id, false);
            _settings.Save();
        }
    }

    /// <summary>取得模块页面内容（懒创建并缓存）；模块未运行时返回 null。</summary>
    public FrameworkElement? GetView(string id)
    {
        if (!_byId.TryGetValue(id, out var entry) || entry.State != ModuleState.Running) return null;
        if (entry.ViewCreated) return entry.View;

        entry.ViewCreated = true;
        try
        {
            entry.View = entry.Instance?.CreateView();
        }
        catch (Exception ex)
        {
            _log.Error($"创建模块界面失败：{id}", ex);
            entry.View = null;
        }
        return entry.View;
    }

    /// <summary>应用退出时停用所有运行中的模块（不修改持久化的启用状态）。</summary>
    public void ShutdownAll()
    {
        foreach (var entry in _modules.ToList())
        {
            try
            {
                if (entry.State == ModuleState.Running)
                {
                    ReleaseModule(entry);
                    _log.Info($"模块已停止：{entry.Manifest.Id}");
                }
                entry.State = ModuleState.Disabled;
            }
            catch (Exception ex)
            {
                _log.Error($"停止模块失败：{entry.Manifest.Id}", ex);
            }
        }
    }

    private void ReleaseModule(ModuleEntry entry)
    {
        var instance = entry.Instance;
        var context = entry.Context;
        var loadContext = entry.LoadContext;

        entry.Instance = null;
        entry.Context = null;
        entry.LoadContext = null;
        entry.View = null;
        entry.ViewCreated = false;

        // 先让模块自己收尾（此时上下文仍可使用），再回收上下文资源与加载上下文
        try { instance?.Dispose(); }
        catch (Exception ex) { _log.Error($"模块 {entry.Manifest.Id} 停用异常", ex); }

        try { context?.Dispose(); }
        catch (Exception ex) { _log.Error($"模块 {entry.Manifest.Id} 上下文清理异常", ex); }

        try { loadContext?.Unload(); }
        catch (Exception ex) { _log.Error($"模块 {entry.Manifest.Id} 卸载异常", ex); }
    }

    private ModuleManifest? ReadManifest(string manifestPath)
    {
        try
        {
            var json = File.ReadAllText(manifestPath);
            var manifest = JsonSerializer.Deserialize<ModuleManifest>(json, ManifestJson);
            if (manifest is null)
            {
                _log.Warn($"模块清单为空：{manifestPath}");
                return null;
            }

            var id = manifest.Id?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!IdPattern.IsMatch(id))
            {
                _log.Warn($"模块清单 id 不合法（仅允许小写字母、数字、短横线、下划线）：{manifestPath}");
                return null;
            }
            if (string.IsNullOrWhiteSpace(manifest.Name) || string.IsNullOrWhiteSpace(manifest.Assembly) || string.IsNullOrWhiteSpace(manifest.EntryType))
            {
                _log.Warn($"模块清单缺少 name / assembly / entryType：{manifestPath}");
                return null;
            }

            return manifest with
            {
                Id = id,
                Name = manifest.Name.Trim(),
                Description = manifest.Description?.Trim() ?? string.Empty,
                Version = string.IsNullOrWhiteSpace(manifest.Version) ? "0.1.0" : manifest.Version.Trim(),
            };
        }
        catch (Exception ex)
        {
            _log.Warn($"读取模块清单失败：{manifestPath} — {ex.Message}");
            return null;
        }
    }

    private static string ResolveWithin(string baseDirectory, string relativePath)
    {
        var baseFull = Path.GetFullPath(baseDirectory);
        if (!baseFull.EndsWith(Path.DirectorySeparatorChar)) baseFull += Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(baseFull, relativePath));
        if (!full.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("模块清单中的程序集路径超出了模块目录");
        return full;
    }

    private static string Describe(Exception ex)
    {
        var innermost = ex;
        while (innermost.InnerException is not null) innermost = innermost.InnerException;
        return ReferenceEquals(innermost, ex) ? ex.Message : $"{ex.Message}（{innermost.Message}）";
    }
}
