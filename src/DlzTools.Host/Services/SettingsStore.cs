using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DlzTools.Host.Services;

public sealed class AppSettings
{
    public int Version { get; set; } = 1;

    public Dictionary<string, ModuleSettingsEntry> Modules { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ModuleSettingsEntry
{
    /// <summary>是否启用；null 表示未设置过，使用模块清单的 defaultEnabled。</summary>
    public bool? Enabled { get; set; }

    /// <summary>模块私有设置，由模块自己决定结构。</summary>
    public JsonElement? Settings { get; set; }
}

/// <summary>
/// 设置存储：%LOCALAPPDATA%\DLZ-TOOLS\settings.json。
/// 文件损坏时备份为 .corrupt 并回到默认值；写入走临时文件 + 替换，避免半截文件。
/// </summary>
public sealed class SettingsStore
{
    private readonly string _path;
    private readonly LogService _log;
    private readonly object _gate = new();
    private AppSettings _data = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public SettingsStore(string path, LogService log)
    {
        _path = path;
        _log = log;
    }

    public void Load()
    {
        lock (_gate)
        {
            _data = new AppSettings();
            if (!File.Exists(_path)) return;
            try
            {
                var json = File.ReadAllText(_path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json)) return;
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.Modules ??= new(StringComparer.OrdinalIgnoreCase);
                    _data = loaded;
                }
            }
            catch (Exception ex)
            {
                _log.Error($"读取设置失败，将使用默认设置：{_path}", ex);
                try
                {
                    var backup = _path + ".corrupt";
                    File.Copy(_path, backup, overwrite: true);
                }
                catch { }
                _data = new AppSettings();
            }
        }
    }

    public bool GetModuleEnabled(string moduleId, bool defaultValue)
    {
        lock (_gate)
        {
            return _data.Modules.TryGetValue(moduleId, out var entry) && entry.Enabled.HasValue
                ? entry.Enabled.Value
                : defaultValue;
        }
    }

    public void SetModuleEnabled(string moduleId, bool enabled)
    {
        lock (_gate)
        {
            GetOrCreate(moduleId).Enabled = enabled;
        }
    }

    public T GetModuleSettings<T>(string moduleId) where T : new()
    {
        lock (_gate)
        {
            if (!_data.Modules.TryGetValue(moduleId, out var entry) || entry.Settings is not { } element)
                return new T();
            if (element.ValueKind != JsonValueKind.Object) return new T();
            try
            {
                return element.Deserialize<T>(JsonOptions) ?? new T();
            }
            catch (Exception ex)
            {
                _log.Error($"模块 {moduleId} 的设置格式无效，已使用默认值", ex);
                return new T();
            }
        }
    }

    public void SaveModuleSettings<T>(string moduleId, T settings)
    {
        lock (_gate)
        {
            GetOrCreate(moduleId).Settings = JsonSerializer.SerializeToElement(settings, JsonOptions);
        }
        Save();
    }

    public void Save()
    {
        lock (_gate)
        {
            try
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var json = JsonSerializer.Serialize(_data, JsonOptions);
                var temp = _path + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception ex)
            {
                _log.Error($"保存设置失败：{_path}", ex);
            }
        }
    }

    private ModuleSettingsEntry GetOrCreate(string moduleId)
    {
        if (!_data.Modules.TryGetValue(moduleId, out var entry))
        {
            entry = new ModuleSettingsEntry();
            _data.Modules[moduleId] = entry;
        }
        return entry;
    }
}
