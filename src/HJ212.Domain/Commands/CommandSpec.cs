namespace HJ212.Domain.Commands;

/// <summary>命令方向，按 HJ 212—2025 表 12 的“上位向现场 / 现场向上位”两列划分。</summary>
public enum CommandDirection
{
    /// <summary>仅上位机下发给现场机（表 12 左列）。本模拟器作为现场机不主动发送。</summary>
    UpstreamToDevice,

    /// <summary>现场机上报给上位机（表 12 右列）。这是本模拟器可主动发送的命令。</summary>
    DeviceToUpstream,

    /// <summary>两个方向都存在（如 9013/9014 通知/数据应答）。</summary>
    Bidirectional
}

public enum CommandKind { Request, Upload, Notify, Interactive }

public enum ReplyPolicy
{
    None,
    /// <summary>先回 9011，执行完回 9012。</summary>
    QnRtn9011,
    /// <summary>回 9013 通知。</summary>
    Notify9013,
    /// <summary>数据上传后等 9014 数据应答。</summary>
    DataRtn9014
}

/// <summary>命令元信息。处理逻辑由应用层分发器提供，领域表只描述协议属性。</summary>
public sealed record CommandSpec(
    int Code,
    string Name,
    CommandDirection Direction,
    CommandKind Kind,
    ReplyPolicy Reply,
    bool SupportsFragmentation,
    bool RequiresEncryption);

public static class CommandRegistry
{
    private static readonly IReadOnlyDictionary<int, CommandSpec> Items = Build();

    public static CommandSpec? Find(int code) => Items.GetValueOrDefault(code);

    public static CommandSpec Get(int code) =>
        Find(code) ?? throw new KeyNotFoundException($"未注册的命令 CN={code}");

    public static IEnumerable<CommandSpec> All => Items.Values.OrderBy(x => x.Code);

    /// <summary>现场机可主动发送的命令（表 12 右列 + 双向交互应答）。</summary>
    public static IEnumerable<CommandSpec> FieldDeviceCommands =>
        All.Where(x => x.Direction is CommandDirection.DeviceToUpstream or CommandDirection.Bidirectional)
            .Where(x => CommandVersionCatalog.SupportsFieldDevice(Protocol.Flag.Version2025, x.Code));

    private static IReadOnlyDictionary<int, CommandSpec> Build()
    {
        var list = new List<CommandSpec>
        {
            // 表 12：初始化命令（左列=上位向现场，右列=现场向上位）
            new(1000, "设置超时时间及重发次数", CommandDirection.UpstreamToDevice, CommandKind.Request, ReplyPolicy.QnRtn9011, false, false),
            new(1001, "上传数采仪硬件序号", CommandDirection.DeviceToUpstream, CommandKind.Notify, ReplyPolicy.Notify9013, false, false),
            new(1002, "设置数采仪 MN 编码", CommandDirection.UpstreamToDevice, CommandKind.Request, ReplyPolicy.QnRtn9011, false, false),
            // 2005 命令列表独命令：保留注册信息供版本化分发使用，不出现在 2025 现场机目录。
            new(1021, "提取/上传污染物报警门限值（2005）", CommandDirection.UpstreamToDevice, CommandKind.Request, ReplyPolicy.QnRtn9011, false, false),
            new(1022, "设置污染物报警门限值（2005）", CommandDirection.UpstreamToDevice, CommandKind.Request, ReplyPolicy.QnRtn9011, false, false),
            new(1031, "提取/上传上位机地址（2005）", CommandDirection.UpstreamToDevice, CommandKind.Request, ReplyPolicy.QnRtn9011, false, false),
            new(1032, "设置上位机地址（2005）", CommandDirection.UpstreamToDevice, CommandKind.Request, ReplyPolicy.QnRtn9011, false, false),
            new(1041, "提取/上传数据上报时间（2005）", CommandDirection.UpstreamToDevice, CommandKind.Request, ReplyPolicy.QnRtn9011, false, false),
            new(1042, "设置数据上报时间（2005）", CommandDirection.UpstreamToDevice, CommandKind.Request, ReplyPolicy.QnRtn9011, false, false),
            new(2071, "取/上传污染物报警记录（2005）", CommandDirection.UpstreamToDevice, CommandKind.Request, ReplyPolicy.QnRtn9011, true, false),
            new(2072, "上传报警事件（2005）", CommandDirection.DeviceToUpstream, CommandKind.Notify, ReplyPolicy.Notify9013, false, false),
            // 表 12：参数命令（提取/上传为同一 CN 的两个方向，现场机侧为“上传”）
            new(1011, "上传现场机时间", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, false, false),
            new(1012, "设置现场机时间", CommandDirection.UpstreamToDevice, CommandKind.Request, ReplyPolicy.QnRtn9011, false, false),
            new(1013, "现场机时间校准请求", CommandDirection.DeviceToUpstream, CommandKind.Notify, ReplyPolicy.Notify9013, false, false),
            new(1014, "现场机获取新密钥", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.Notify9013, false, true),
            new(1061, "上传实时数据间隔", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, false, false),
            new(1062, "设置实时数据间隔", CommandDirection.UpstreamToDevice, CommandKind.Request, ReplyPolicy.QnRtn9011, false, false),
            new(1063, "上传分钟数据间隔", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, false, false),
            new(1064, "设置分钟数据间隔", CommandDirection.UpstreamToDevice, CommandKind.Request, ReplyPolicy.QnRtn9011, false, false),
            new(1072, "设置现场机访问密码", CommandDirection.UpstreamToDevice, CommandKind.Request, ReplyPolicy.QnRtn9011, false, false),
            // 表 12：数据命令（现场机侧均为“上传”）
            new(2011, "上传污染物实时数据", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, false, true),
            new(2012, "停止上传污染物实时数据", CommandDirection.UpstreamToDevice, CommandKind.Notify, ReplyPolicy.Notify9013, false, false),
            new(2013, "上传原始监测数据（周期性）", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, true, true),
            new(2021, "上传设备运行状态数据", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, false, true),
            new(2022, "停止上传设备运行状态数据", CommandDirection.UpstreamToDevice, CommandKind.Notify, ReplyPolicy.Notify9013, false, true),
            new(2031, "上传污染物日历史数据", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, true, true),
            new(2041, "上传设备运行时间日历史数据", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, true, true),
            new(2051, "上传污染物分钟数据", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, true, true),
            new(2052, "上传噪声单次测量数据", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, false, true),
            new(2061, "上传污染物小时数据", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, true, true),
            new(2062, "上传自动标样核查（校准）数据", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, false, true),
            new(2081, "上传数采仪开机时间", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.DataRtn9014, false, true),
            new(2111, "上传炉膛温度 5min 均值", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.DataRtn9014, false, true),
            // 表 12：控制命令——现场机侧只有 3015/3018/3019/3020 的“上传”形式
            new(3015, "上传留样信息", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.DataRtn9014, false, false),
            new(3018, "上传出样时长", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, false, false),
            new(3019, "上传设备唯一标识", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, false, false),
            new(3020, "上传现场机信息", CommandDirection.DeviceToUpstream, CommandKind.Upload, ReplyPolicy.QnRtn9011, false, true),
            // 表 12：交互命令——9011/9012 由现场机回应，9013/9014 双向，9015 心跳
            new(9011, "请求应答", CommandDirection.DeviceToUpstream, CommandKind.Interactive, ReplyPolicy.None, false, false),
            new(9012, "执行结果应答", CommandDirection.DeviceToUpstream, CommandKind.Interactive, ReplyPolicy.None, false, false),
            new(9013, "通知应答", CommandDirection.Bidirectional, CommandKind.Interactive, ReplyPolicy.None, false, false),
            new(9014, "数据应答", CommandDirection.Bidirectional, CommandKind.Interactive, ReplyPolicy.None, false, false),
            new(9015, "心跳包", CommandDirection.DeviceToUpstream, CommandKind.Interactive, ReplyPolicy.Notify9013, false, false)
        };

        // 其余控制命令均为上位机下发（3011~3014、3016~3017、3021~3024），现场机只接收并应答。
        foreach (var code in Enumerable.Range(3011, 14).Where(c => c is not (3015 or 3018 or 3019 or 3020)))
            list.Add(new CommandSpec(code, $"控制命令 {code}", CommandDirection.UpstreamToDevice,
                CommandKind.Request, ReplyPolicy.QnRtn9011, false, false));

        return list.ToDictionary(x => x.Code);
    }
}
