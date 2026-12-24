namespace DlzTools.Core;

/// <summary>模块生命周期状态。</summary>
public enum ModuleState
{
    /// <summary>已停用，程序集未加载。</summary>
    Disabled,

    /// <summary>已加载并初始化完成，正在运行。</summary>
    Running,

    /// <summary>启用过程中发生异常，当前未运行。</summary>
    Faulted,
}

/// <summary>模块清单，对应模块目录下的 module.json。</summary>
public sealed record ModuleManifest
{
    /// <summary>唯一标识，小写字母、数字、短横线，例如 quick-note。</summary>
    public required string Id { get; init; }

    /// <summary>显示名称。</summary>
    public required string Name { get; init; }

    /// <summary>一句话说明。</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>模块版本。</summary>
    public string Version { get; init; } = "0.1.0";

    /// <summary>入口程序集文件名，必须位于模块目录内。</summary>
    public required string Assembly { get; init; }

    /// <summary>实现 IToolModule 的完整类型名。</summary>
    public required string EntryType { get; init; }

    public string Author { get; init; } = string.Empty;

    /// <summary>没有用户设置时，默认是否启用。</summary>
    public bool DefaultEnabled { get; init; }
}
