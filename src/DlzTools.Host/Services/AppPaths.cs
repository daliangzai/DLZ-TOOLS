using System.IO;

namespace DlzTools.Host.Services;

/// <summary>应用使用的标准路径，全部集中在 %LOCALAPPDATA%\DLZ-TOOLS 与程序目录下。</summary>
public static class AppPaths
{
    public const string AppName = "DLZ-TOOLS";

    /// <summary>%LOCALAPPDATA%\DLZ-TOOLS</summary>
    public static string RootDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);

    public static string SettingsFile => Path.Combine(RootDirectory, "settings.json");

    public static string LogsDirectory => Path.Combine(RootDirectory, "logs");

    public static string LogFile => Path.Combine(LogsDirectory, "dlz-tools.log");

    /// <summary>程序目录下的 modules 文件夹（发布后与 exe 同级）。</summary>
    public static string ModulesDirectory => Path.Combine(AppContext.BaseDirectory, "modules");

    public static void EnsureCreated()
    {
        try
        {
            Directory.CreateDirectory(RootDirectory);
            Directory.CreateDirectory(LogsDirectory);
        }
        catch
        {
            // 路径不可写时由后续日志与设置保存各自兜底，不阻塞启动
        }
    }
}

public static class AppInfo
{
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var v = typeof(AppInfo).Assembly.GetName().Version;
        return v is null ? "0.1.0" : $"{v.Major}.{v.Minor}.{Math.Max(v.Build, 0)}";
    }
}
