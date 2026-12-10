using HJ212.Application.Ports;
using HJ212.Domain.Protocol;

namespace HJ212.Application.Services;

/// <summary>运行时可配置参数，由 UI/JSON 注入。</summary>
public sealed class SimulatorSettings
{
    public const string DefaultResponseCp3018 = "PolId={PolId:w01018};Stime=40";
    public const string DefaultResponseCp3019 = "PolId={PolId:w01018};{PolId:w01018}-SN=6970000000001ABCDEFG1234";
    public const string DefaultResponseCp3020 = "DataTime={Now14};PolId={PolId:w01018};i11001-Info=//清洗管路//";

    /// <summary>协议版本对应的 Flag 版本号：0=2005, 1=2017, 2=2025。仅 2025 支持 SM4 加密。</summary>
    public int ProtocolVersion { get; set; } = Flag.Version2025;

    public TransportMode Mode { get; set; } = TransportMode.Client;
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 8000;
    public string Mn { get; set; } = MnCode.Sample;
    public string Password { get; set; } = Domain.Protocol.Password.Default;
    public string St { get; set; } = StCode.Water;
    private string _initialKey = "0000000000000000";
    private string _key = "0000000000000000";
    /// <summary>
    /// 用户配置的初始密钥（界面 Key 框）。设置 Key 时会同步更新它，保证程序化调用只设 Key 也生效；
    /// 但 1014 下发的新密钥必须走 SetRuntimeKey，不改写 InitialKey——否则重连后未更新密钥的 MN
    /// 会被套上新密钥，破坏按 MN 隔离。
    /// </summary>
    public string InitialKey
    {
        get => _initialKey;
        set { _initialKey = value ?? string.Empty; _key = _initialKey; }
    }
    /// <summary>当前运行时密钥（1014 下发后更新），供 UI 显示/兼容；新会话建槽不以它为来源。</summary>
    public string Key
    {
        get => _key;
        set { _key = value ?? string.Empty; _initialKey = _key; }
    }

    /// <summary>1014 下发新密钥：只改运行时值，保留用户配置的 InitialKey。</summary>
    public void SetRuntimeKey(string newKey) => _key = newKey ?? string.Empty;
    public bool AutoReconnect { get; set; } = true;
    public bool AutoHeartbeat { get; set; } = true;
    public int HeartbeatSeconds { get; set; } = 60;
    /// <summary>连接/监听时是否自动启动定时上报。置 false 表示必须由用户手动点「开始定时发送」。</summary>
    public bool AutoReport { get; set; }
    public int ReportIntervalSeconds { get; set; } = 10;
    /// <summary>推送次数上限；0 表示持续推送。</summary>
    public int ReportCount { get; set; }
    public bool EnableHandshake { get; set; }

    public FaultKind FaultKind { get; set; } = FaultKind.None;
    public int FaultProbabilityPercent { get; set; } = 100;
    public string FaultField { get; set; } = "MN";

    /// <summary>时序故障：不应答/延迟应答/丢弃数据。</summary>
    public bool SuppressAck { get; set; }

    /// <summary>数据上传报文 Flag.D：是否需要上位机回 9014（附录 C.55~C.58）。</summary>
    public bool DataUploadNeedAck { get; set; } = true;

    /// <summary>
    /// 现场机响应 3018/3019/3020 查询时使用的 CP 模板。
    /// 占位符：{PolId} 取请求 CP 的 PolId，请求未带时使用 {PolId:默认值} 中的默认值；{Now14} 取当前时间 yyyyMMddHHmmss。
    /// 模板为空时 CommandDispatcher 回退到标准示例值，避免生成非法 CP。
    /// </summary>
    public string ResponseCp3018 { get; set; } = DefaultResponseCp3018;
    public string ResponseCp3019 { get; set; } = DefaultResponseCp3019;
    public string ResponseCp3020 { get; set; } = DefaultResponseCp3020;

    public int AckDelayMs { get; set; }
    public bool DropData { get; set; }

    // 线路帧遵循 HJ 212—2025 附录 A.2：加密数据区为 {0xNN,...} Hex 文本，
    // 长度字段与 CRC 均按明文计算；不再有裸二进制密文格式选项。

    /// <summary>数据段字符上限；超过即按标准分包（8.1.2：数据段超 1024 字符应分包）。</summary>
    public int MaxDataSegmentCharacters { get; set; } = 1024;
    public int AckTimeoutMs { get; set; } = 10000;
    public int AckRetryCount { get; set; } = 3;

    public TransportConfig ToTransportConfig() => new(Mode, Host, Port, AutoReconnect, 3000, 8);

    public FaultInjectionOptions ToFaultOptions() => new(FaultKind, FaultProbabilityPercent, FaultField);
}

/// <summary>应用层发往网络的消息描述。</summary>
public sealed record OutboundMessage(
    Packet Packet,
    TimeSpan Delay = default,
    bool IsFragment = false,
    bool Suppress = false,
    FaultInjectionOptions? Faults = null);

public sealed record DispatchResult(
    IReadOnlyList<OutboundMessage> Messages,
    string? Note = null,
    bool Accepted = true);
