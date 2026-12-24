using System.IO;
using System.Text;
using DlzTools.Core;

namespace DlzTools.Host.Services;

/// <summary>轻量文件日志：每次写完即刷新，超过 2 MB 自动轮转，写入失败静默兜底。</summary>
public sealed class LogService : IDisposable
{
    private const long MaxBytes = 2 * 1024 * 1024;

    private readonly string _path;
    private readonly object _gate = new();
    private StreamWriter? _writer;
    private long _written;
    private bool _disposed;

    public LogService(string path)
    {
        _path = path;
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            _written = File.Exists(path) ? new FileInfo(path).Length : 0;
            OpenWriter();
        }
        catch
        {
            _writer = null;
        }
    }

    public void Info(string message) => Write("INFO ", message, null);

    public void Warn(string message) => Write("WARN ", message, null);

    public void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    public IModuleLog ForModule(string moduleId) => new ModuleLog(this, moduleId);

    private void Write(string level, string message, Exception? exception)
    {
        var sb = new StringBuilder();
        sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(" [").Append(level).Append("] ").Append(message);
        if (exception is not null) sb.AppendLine().Append(exception);
        var line = sb.ToString();

        lock (_gate)
        {
            if (_disposed || _writer is null) return;
            try
            {
                _writer.WriteLine(line);
                _written += line.Length * 2L + 2;
                if (_written >= MaxBytes) Rotate();
            }
            catch
            {
                // 日志不可写不应影响主流程
            }
        }
    }

    private void Rotate()
    {
        try
        {
            _writer?.Dispose();
            _writer = null;
            var old = _path + ".old";
            if (File.Exists(old)) File.Delete(old);
            if (File.Exists(_path)) File.Move(_path, old);
            _written = 0;
            OpenWriter();
        }
        catch
        {
            try { OpenWriter(); } catch { _writer = null; }
        }
    }

    private void OpenWriter()
    {
        var fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _writer?.Dispose(); } catch { }
            _writer = null;
        }
    }

    private sealed class ModuleLog(LogService inner, string moduleId) : IModuleLog
    {
        public void Info(string message) => inner.Info($"[{moduleId}] {message}");
        public void Warn(string message) => inner.Warn($"[{moduleId}] {message}");
        public void Error(string message, Exception? exception = null) => inner.Error($"[{moduleId}] {message}", exception);
    }
}
