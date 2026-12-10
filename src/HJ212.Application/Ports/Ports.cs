using HJ212.Domain.Protocol;
using HJ212.Domain.Session;

namespace HJ212.Application.Ports;

public enum TransportMode { Client, Server }

public enum ConnectionState { Disconnected, Connecting, Connected, Listening, Reconnecting, Failed }

public sealed record TransportConfig(
    TransportMode Mode,
    string Host = "127.0.0.1",
    int Port = 8000,
    bool AutoReconnect = true,
    int ReconnectDelayMs = 3000,
    int MaxClients = 8);

public interface ITcpTransport : IAsyncDisposable
{
    Task StartAsync(TransportConfig config, CancellationToken ct);

    Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken ct);

    IAsyncEnumerable<ReadOnlyMemory<byte>> ReceiveAsync(CancellationToken ct);

    ConnectionState State { get; }

    event EventHandler<ConnectionState>? StateChanged;
}

public interface IPacketCodec
{
    byte[] Encode(Packet packet, string? key = null, FaultInjectionOptions? faults = null);

    Packet Decode(ReadOnlyMemory<byte> frame, string? key = null);
}

public interface IClock
{
    DateTimeOffset Now { get; }
}

public interface ISessionStore
{
    void Save(Interaction interaction);

    Interaction? Get(string qn);

    /// <summary>按已发出数据包/分包的 QN 反查交互（9014 使用数据 QN）。</summary>
    Interaction? GetByDataQn(string qn);

    void TrackDataQn(string requestQn, string dataQn);

    void Remove(string qn);

    /// <summary>枚举全部在册交互（供超时清理扫描）。</summary>
    IReadOnlyList<Interaction> All { get; }

    /// <summary>按最后更新时间清理超时交互，返回被清理的请求 QN。</summary>
    IReadOnlyList<string> PurgeExpired(TimeSpan timeout);
}

public enum LogDirection { Sent, Received, Info, Error }

public sealed record LogEntry(
    DateTimeOffset Time,
    LogDirection Direction,
    int Cn,
    string CnName,
    string Qn,
    string Raw,
    string Plain,
    bool CrcOk,
    string? Fragment,
    string? Injection,
    string? Diagnostic = null);

public interface ITraceLog
{
    void Write(LogEntry entry);

    IReadOnlyList<LogEntry> Recent(int count = 500);

    event EventHandler<LogEntry>? EntryAdded;
}

/// <summary>
/// 日志导出所需的系统交互（选择目录、写入剪贴板）。
/// 由表现层实现，使 ViewModel 不直接依赖具体窗口/剪贴板 API，便于跨平台与测试。
/// </summary>
public interface ILogExportService
{
    /// <summary>弹出目录选择对话框；返回 null 表示用户取消。</summary>
    Task<string?> PickDirectoryAsync(string? initialDirectory = null);

    /// <summary>把文本复制到系统剪贴板。</summary>
    Task CopyToClipboardAsync(string text);
}
