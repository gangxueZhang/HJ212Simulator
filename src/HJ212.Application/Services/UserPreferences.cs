namespace HJ212.Application.Services;

/// <summary>
/// 需要在下次启动时恢复的界面配置。只保存用户配置，不保存连接状态、日志、解析结果和 QN 等运行数据。
/// 字符串使用可空类型，使旧版本配置缺少字段时可以沿用当前程序的默认值。
/// </summary>
public sealed class UserPreferences
{
    public int SchemaVersion { get; set; } = 1;

    public int? ModeIndex { get; set; }
    public string? Host { get; set; }
    public string? Port { get; set; }
    public string? TimeoutSeconds { get; set; }
    public string? RetryCount { get; set; }
    public bool? DataUploadNeedAck { get; set; }

    public int? ReportSeconds { get; set; }
    public int? ReportCount { get; set; }
    public bool? AutoHeartbeat { get; set; }
    public string? HeartbeatSeconds { get; set; }
    public bool? EnableHandshake { get; set; }

    public int? StandardIndex { get; set; }
    public string? StIndex { get; set; }
    public string? Mn { get; set; }
    public string? Pw { get; set; }
    public string? Key { get; set; }
    public bool? EnableSm4 { get; set; }

    public string? ManualCn { get; set; }
    public string? CommandVariantId { get; set; }
    public string? ManualCp { get; set; }
    public bool? AutoRefreshQn { get; set; }
    public bool? ManualNeedReply { get; set; }
    public bool? ManualReupload { get; set; }
    public bool? ManualFragment { get; set; }
    public string? ManualPnum { get; set; }
    public string? ManualPno { get; set; }
    public bool? AllowManualEdit { get; set; }
    public string? PreviewFrame { get; set; }

    public bool? EnableAutoFragment { get; set; }
    public string? MaxFragmentBytes { get; set; }
    public string? ResponseCp3018 { get; set; }
    public string? ResponseCp3019 { get; set; }
    public string? ResponseCp3020 { get; set; }

    public int? FaultIndex { get; set; }
    public int? FaultProbability { get; set; }
    public bool? SuppressAck { get; set; }
    public bool? DropData { get; set; }

    public bool? SimpleLogView { get; set; }
    public bool? AutoScrollLog { get; set; }
    public string? LogFilter { get; set; }

    /// <summary>界面主题标识：System（跟随系统）/ Light / Dark；缺失时按跟随系统处理。</summary>
    public string? ThemeMode { get; set; }
}

/// <summary>用户配置存储抽象，便于界面与具体 JSON 文件实现分离。</summary>
public interface IUserPreferencesStore
{
    /// <summary>读取配置；文件不存在、无权限或内容损坏时返回 null，不阻止程序启动。</summary>
    UserPreferences? Load();

    /// <summary>持久化配置；实现应尽量避免写入中断留下半个 JSON 文件。</summary>
    void Save(UserPreferences preferences);
}
