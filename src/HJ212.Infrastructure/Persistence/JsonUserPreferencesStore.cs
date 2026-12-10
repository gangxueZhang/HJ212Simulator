using System.Text.Json;
using HJ212.Application.Services;

namespace HJ212.Infrastructure.Persistence;

/// <summary>
/// JSON 用户配置存储。默认优先使用程序目录的 settings.json（便携模式），
/// 程序目录不可写时回退到 %LOCALAPPDATA%\HJ212Simulator\settings.json。
/// </summary>
public sealed class JsonUserPreferencesStore : IUserPreferencesStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _primaryPath;
    private readonly string? _fallbackPath;
    private readonly object _sync = new();

    public JsonUserPreferencesStore(string primaryPath, string? fallbackPath = null)
    {
        if (string.IsNullOrWhiteSpace(primaryPath)) throw new ArgumentException("配置路径不能为空", nameof(primaryPath));
        _primaryPath = primaryPath;
        _fallbackPath = string.IsNullOrWhiteSpace(fallbackPath) ? null : fallbackPath;
    }

    public static JsonUserPreferencesStore CreateDefault() => new(
        Path.Combine(AppContext.BaseDirectory, "settings.json"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HJ212Simulator", "settings.json"));

    public UserPreferences? Load()
    {
        lock (_sync)
        {
            foreach (var path in CandidatePaths())
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    var json = File.ReadAllText(path);
                    return JsonSerializer.Deserialize<UserPreferences>(json, SerializerOptions);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    // 单个位置读取失败时尝试备用位置；损坏文件不在这里删除或覆盖。
                }
            }
            return null;
        }
    }

    public void Save(UserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        var json = JsonSerializer.Serialize(preferences, SerializerOptions);
        lock (_sync)
        {
            Exception? primaryError = null;
            try
            {
                WriteAtomically(_primaryPath, json);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                primaryError = ex;
            }

            if (_fallbackPath is null)
                throw new IOException("无法写入用户配置文件", primaryError);

            try
            {
                WriteAtomically(_fallbackPath, json);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException("程序目录和用户目录均无法保存配置", new AggregateException(primaryError!, ex));
            }
        }
    }

    private IEnumerable<string> CandidatePaths()
    {
        yield return _primaryPath;
        if (_fallbackPath is not null && !string.Equals(_fallbackPath, _primaryPath, StringComparison.OrdinalIgnoreCase))
            yield return _fallbackPath;
    }

    private static void WriteAtomically(string path, string json)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }
}
