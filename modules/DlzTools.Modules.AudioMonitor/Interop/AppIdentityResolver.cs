using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DlzTools.Modules.AudioMonitor.Interop;

internal sealed class AppIdentity
{
    public required string DisplayName { get; init; }
    public ImageSource? Icon { get; init; }
}

/// <summary>
/// 由可执行文件路径解析程序的显示名与图标，按路径缓存。
/// 可在任意线程调用：生成的 ImageSource 均已 Freeze。
/// </summary>
internal static class AppIdentityResolver
{
    private static readonly ConcurrentDictionary<string, AppIdentity> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<ImageSource?> FallbackIcon = new(CreateFallbackIcon, LazyThreadSafetyMode.ExecutionAndPublication);

    public static AppIdentity Resolve(string? exePath, uint pid, string? fallbackName)
    {
        if (!string.IsNullOrEmpty(exePath))
        {
            try
            {
                return Cache.GetOrAdd(exePath, static path => Create(path));
            }
            catch
            {
                // 落到兜底名称
            }
        }

        string name = string.IsNullOrWhiteSpace(fallbackName) ? $"进程 {pid}" : $"{fallbackName} (PID {pid})";
        return new AppIdentity { DisplayName = name, Icon = FallbackIcon.Value };
    }

    private static AppIdentity Create(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(info.FileDescription)) name = info.FileDescription.Trim();
        }
        catch
        {
            // 版本信息不可读时使用文件名
        }

        return new AppIdentity
        {
            DisplayName = string.IsNullOrWhiteSpace(name) ? path : name,
            Icon = LoadIcon(path) ?? FallbackIcon.Value,
        };
    }

    private static ImageSource? LoadIcon(string path)
    {
        IntPtr hIcon = IntPtr.Zero;
        try
        {
            var info = new NativeMethods.ShFileInfo();
            IntPtr result = NativeMethods.SHGetFileInfo(
                path, 0, ref info, (uint)Marshal.SizeOf<NativeMethods.ShFileInfo>(),
                NativeMethods.ShgfiIcon | NativeMethods.ShgfiLargeIcon);
            if (result != IntPtr.Zero && info.hIcon != IntPtr.Zero) hIcon = info.hIcon;

            if (hIcon == IntPtr.Zero && NativeMethods.ExtractIconEx(path, 0, out IntPtr large, out IntPtr small, 1) > 0)
            {
                hIcon = large != IntPtr.Zero ? large : small;
                if (large != IntPtr.Zero && small != IntPtr.Zero) NativeMethods.DestroyIcon(small);
            }

            if (hIcon == IntPtr.Zero) return null;

            var source = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hIcon != IntPtr.Zero) NativeMethods.DestroyIcon(hIcon);
        }
    }

    private static ImageSource? CreateFallbackIcon()
    {
        var group = new GeometryGroup();
        group.Children.Add(new RectangleGeometry(new Rect(0, 0, 32, 32), 7, 7));
        var image = new DrawingImage(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(0x37, 0x41, 0x51)), null, group));
        image.Freeze();
        return image;
    }
}
