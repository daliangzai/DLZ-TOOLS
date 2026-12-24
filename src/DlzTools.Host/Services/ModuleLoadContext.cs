using System.Reflection;
using System.Runtime.Loader;

namespace DlzTools.Host.Services;

/// <summary>
/// 每个模块独立的可回收 AssemblyLoadContext。
/// 共享契约 DlzTools.Core 始终回落到宿主默认上下文，保证接口类型一致；
/// 模块私有依赖从模块目录解析。
/// </summary>
internal sealed class ModuleLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver? _resolver;

    public ModuleLoadContext(string assemblyPath, string moduleId)
        : base($"Module:{moduleId}", isCollectible: true)
    {
        try
        {
            _resolver = new AssemblyDependencyResolver(assemblyPath);
        }
        catch
        {
            _resolver = null;
        }
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (string.Equals(assemblyName.Name, "DlzTools.Core", StringComparison.OrdinalIgnoreCase))
            return null; // 使用宿主默认上下文里的契约程序集

        var path = _resolver?.ResolveAssemblyToPath(assemblyName);
        return path is not null ? LoadFromAssemblyPath(path) : null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver?.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is not null ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
    }
}
