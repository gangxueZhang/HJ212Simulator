using System.Text.RegularExpressions;
using HJ212.Domain.Protocol;
using HJ212.Domain.Simulation;

namespace HJ212.Domain.Commands;

/// <summary>附录 C 示例对应的应答流程类型。</summary>
public enum CommandFlow
{
    /// <summary>9011 + 9012，无数据回传（如 2011 取实时数据）。</summary>
    RequestOnly,

    /// <summary>9011 + 同 CN 响应 + 9012（如 1011/1061/3018）。</summary>
    RequestWithResponse,

    /// <summary>9011 + 数据上传（可分包、可 9014）+ 9012（历史数据查询）。</summary>
    RequestWithDataUpload,

    /// <summary>只回 9013（通知类、现场机获取新密钥）。</summary>
    NotifyOnly,

    /// <summary>现场机主动上传，按 Flag.D 决定是否等 9014。</summary>
    DataUpload,

    /// <summary>交互命令（心跳、9011~9014）。</summary>
    Interactive
}

/// <summary>
/// 命令的一个具体变体。HJ 212—2025 表 12 中同一 CN 常同时出现在
/// “上位向现场”和“现场向上位”两列（如 1011 提取/上传现场机时间、1014 获取/下发新密钥），
/// 两者 CP 与应答流程不同，因此必须在选择层面拆开。
/// </summary>
public sealed record CommandCpVariant(
    string Id,
    int Cn,
    string Name,
    CommandDirection Direction,
    CommandFlow Flow,
    string CpTemplate,
    string Hint,
    bool IsFixedCp = true,
    bool AllowPointInsertion = false)
{
    public string DisplayName => $"{Cn} {Name}";

    /// <summary>是否为本现场机可主动发送的命令（表 12“现场向上位”列）。</summary>
    public bool IsFieldDeviceCommand => Direction == CommandDirection.DeviceToUpstream;

    /// <summary>
    /// 当前命令插入监测点位时应生成的字段后缀（如 2051 分钟数据的 Min/Avg/Max/Flag）。
    /// 从附录 C 标准 CP 模板中的示例字段自动提取，避免插入逻辑写死 Rtd。
    /// 同时识别点位字段（w01018-Cou）、设备字段（SB1-RS）与噪声字段（L5-Data）。
    /// 模板未给出任何字段时回退为实时数据 Rtd/Flag。
    /// </summary>
    public IReadOnlyList<string> PointFieldSuffixes
    {
        get
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var suffixes = new List<string>();
            foreach (Match match in Regex.Matches(CpTemplate,
                         @"(?<![A-Za-z0-9])[A-Za-z][A-Za-z0-9]*-([A-Za-z][A-Za-z0-9]*)\s*="))
            {
                var suffix = match.Groups[1].Value;
                if (seen.Add(suffix)) suffixes.Add(suffix);
            }
            return suffixes.Count > 0 ? suffixes : ["Rtd", "Flag"];
        }
    }

    /// <summary>
    /// 数据区是否允许插入附录 B 监测点位。1014 获取新密钥、1011 上传系统时间、1061/1063 间隔、
    /// 3018/3019/3020 等命令的 CP 由标准固定为特定字段，插入点位会破坏报文语义，必须禁止。
    /// 仅数据上传类（20xx 监测/运行状态/历史数据等）允许按点位增删字段。
    /// </summary>
    public bool IsPointInsertionAllowed => !IsFixedCp || AllowPointInsertion;

    /// <summary>按标准附录 C 的字段格式渲染模板；占位符只替换值，不改动字段名。</summary>
    public string RenderCp(DateTimeOffset now, string currentKey = "", string? st = null)
        => RenderCpCore(now, currentKey, st, adaptPointsToSt: true);

    /// <summary>
    /// 渲染 CP，但保留模板中的示例点位编码（不按 ST 适配）。
    /// 供领域测试校验附录 C 原始示例字段格式使用。
    /// </summary>
    public string RenderCpTemplateOnly(DateTimeOffset now, string currentKey = "")
        => RenderCpCore(now, currentKey, st: null, adaptPointsToSt: false);

    private string RenderCpCore(DateTimeOffset now, string currentKey, string? st, bool adaptPointsToSt)
    {
        var beginHour = now.ToString("yyyyMMddHH0000");
        var endHour = now.AddHours(1).ToString("yyyyMMddHH0000");
        var cp = CpTemplate
            .Replace("{Now14}", now.ToString("yyyyMMddHHmmss"), StringComparison.Ordinal)
            .Replace("{Now17}", now.ToString("yyyyMMddHHmmssfff"), StringComparison.Ordinal)
            .Replace("{BeginHour}", beginHour, StringComparison.Ordinal)
            .Replace("{EndHour}", endHour, StringComparison.Ordinal)
            .Replace("{NewSK}", string.IsNullOrEmpty(currentKey) ? "0000000000000000" : currentKey, StringComparison.Ordinal);

        // {PolId} 与示例点位编码必须跟随系统 ST 类别：
        // 大气污染源(31)→a 废气点位、地表水体环境污染源(32)→w 废水点位、噪声(23)→噪声点位。
        // 这样 CP 里出现的点位与界面按 ST 过滤的"插入监测点位"下拉框一致。
        var points = string.IsNullOrEmpty(st) ? [] : MonitoringPointCatalog.ForSt(st);

        // 先把附录 C 写死的示例点位替换为当前 ST 类别的真实点位（同一编码多处出现保持一致），
        // 再替换 {PolId}，避免把刚生成的 PolId 当作示例点位二次替换。
        if (adaptPointsToSt && points.Count > 0 && IsPointInsertionAllowed)
            cp = AdaptExamplePointsToSt(cp, points);

        // PolId 回退策略：
        // - 未传 st（兼容旧调用/测试）：保持附录 C 原始默认 w01018；
        // - 传了 st 但附录 B 未定义该系统 ST 的点位编码（如土壤/振动/电磁/生态等）：
        //   留空由现场人员按实际填写，绝不硬塞 w 废水点位造成"CP 有 w 但下拉搜不到"的错位。
        var representativePolId = points.Count > 0
            ? points[0].Code
            : string.IsNullOrEmpty(st) ? "w01018" : string.Empty;
        cp = cp.Replace("{PolId}", representativePolId, StringComparison.Ordinal);
        return cp;
    }

    /// <summary>
    /// 把 CP 中附录 C 写死的示例点位编码（如 w01018 / a01901），按出现顺序替换为当前 ST
    /// 类别下的真实点位编码，避免"CP 里是 w 点位、下拉框按 ST 只显示 a 点位"的错位。
    /// 同一编码在 CP 中多处出现（如 -Rtd 与 -Flag）时保持一致映射。
    /// </summary>
    private static string AdaptExamplePointsToSt(
        string cp, IReadOnlyList<MonitoringPoint> points)
    {
        // 附录 B 监测点位编码：单字母前缀 + 5 位数字（如 w01018、a01901）。
        // 按 CP 中首次出现顺序依次映射到当前 ST 的点位，同一编码多处出现保持一致。
        var pattern = @"(?<![A-Za-z0-9])[a-zA-Z]\d{5}(?![A-Za-z0-9])";
        var mapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var next = 0;
        foreach (Match match in Regex.Matches(cp, pattern))
        {
            var code = match.Value;
            if (mapping.ContainsKey(code)) continue;
            mapping[code] = points[next % points.Count].Code;
            next++;
        }

        foreach (var (original, replacement) in mapping)
            cp = Regex.Replace(cp,
                @"(?<![A-Za-z0-9])" + Regex.Escape(original) + @"(?![A-Za-z0-9])",
                replacement);
        return cp;
    }
}

/// <summary>HJ 212—2025 表 12 + 附录 C 标准命令 CP 模板目录。</summary>
public static class CommandCpCatalog
{
    public static readonly IReadOnlyList<CommandCpVariant> All = Build();

    /// <summary>2025 表 12 右列的现场机命令，保留给只需要最新版目录的调用方。</summary>
    public static IReadOnlyList<CommandCpVariant> FieldDeviceCommands =>
        FieldDeviceCommandsForVersion(Flag.Version2025);

    /// <summary>按协议版本返回现场机可主动发送的命令，UI 手动构造必须使用该入口。</summary>
    public static IReadOnlyList<CommandCpVariant> FieldDeviceCommandsForVersion(int version) =>
        All.Where(v => v.IsFieldDeviceCommand && CommandVersionCatalog.SupportsFieldDevice(version, v.Cn)).ToArray();

    public static CommandCpVariant? Find(string? id) =>
        id is not null ? All.FirstOrDefault(v => v.Id == id) : null;

    public static CommandCpVariant? FirstFor(int cn) => All.FirstOrDefault(v => v.Cn == cn);

    /// <summary>按 CN 取现场机侧的变体；指定版本时同时过滤该版本不支持的命令。</summary>
    public static CommandCpVariant? FirstFieldDeviceFor(int cn, int? version = null) =>
        All.FirstOrDefault(v => v.Cn == cn && v.IsFieldDeviceCommand &&
            (!version.HasValue || CommandVersionCatalog.SupportsFieldDevice(version.Value, cn)));

    /// <summary>取当前版本上位机下发变体，避免把同 CN 的另一版本/另一方向流程混用。</summary>
    public static CommandCpVariant? FirstUpstreamForVersion(int version, int cn) =>
        All.FirstOrDefault(v => v.Cn == cn && v.Direction == CommandDirection.UpstreamToDevice &&
            CommandVersionCatalog.SupportsUpstreamToDevice(version, cn));

    private static IReadOnlyList<CommandCpVariant> Build()
    {
        var list = new List<CommandCpVariant>
        {
            // ===== 2005 命令列表及附录 C：旧版独命令/方向，不能套用 2025 的同名 CN 语义 =====
            new("1001-2005", 1001, "设置超限报警时间（2005）", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                string.Empty, "2005 上位机下发；与 2025 的上传硬件序号 1001 不同", IsFixedCp: false),
            new("1021-2005-down", 1021, "提取污染物报警门限值（2005）", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithResponse,
                "PolId=101", "2005 上位机下发：PolId；现场机回同名 1021 + LowValue/UpValue"),
            new("1021-2005-up", 1021, "上传污染物报警门限值（2005）", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "101-LowValue=1.1,101-UpValue=9.9", "2005 附录 C：xxx-LowValue、xxx-UpValue"),
            new("1022-2005", 1022, "设置污染物报警门限值（2005）", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "101-LowValue=1.1,101-UpValue=9.9", "2005 上位机下发：LowValue/UpValue"),
            new("1031-2005-down", 1031, "提取上位机地址（2005）", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithResponse,
                string.Empty, "2005 上位机请求 CP 为空；现场机回同名 1031 + AlarmTarget"),
            new("1031-2005-up", 1031, "上传上位机地址（2005）", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "AlarmTarget=3882566", "2005 附录 C：AlarmTarget"),
            new("1032-2005", 1032, "设置上位机地址（2005）", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "AlarmTarget=3882566", "2005 上位机下发：AlarmTarget"),
            new("1041-2005-down", 1041, "提取数据上报时间（2005）", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithResponse,
                string.Empty, "2005 上位机请求 CP 为空；现场机回同名 1041 + ReportTime"),
            new("1041-2005-up", 1041, "上传数据上报时间（2005）", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "ReportTime=0101", "2005 附录 C：ReportTime，前两位小时、后两位分钟"),
            new("1042-2005", 1042, "设置数据上报时间（2005）", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "ReportTime=0101", "2005 上位机下发：ReportTime"),
            new("2071-2005-down", 2071, "取污染物报警记录（2005）", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithDataUpload,
                "BeginTime={BeginHour};EndTime={EndHour}", "2005 上位机下发：BeginTime、EndTime"),
            new("2071-2005-up", 2071, "上传污染物报警记录（2005）", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "DataTime={Now14};101-Ala=1.1", "2005 附录 C：DataTime、xxx-Ala"),
            new("2072-2005", 2072, "上传报警事件（2005）", CommandDirection.DeviceToUpstream, CommandFlow.NotifyOnly,
                "AlarmTime={Now14};101-Ala=1.1,AlarmType=1", "2005 附录 C：AlarmTime、xxx-Ala、AlarmType；上位机回 9013"),

            // ===== 2017 表 9 独有命令/方向：2025 已删除 =====
            new("3015-2017-down", 3015, "超标留样（2017）", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "PolId=w01018", "2017 上位机下发留样请求；2025 仅保留现场机上传留样信息"),
            new("3016-2017", 3016, "设置采样时间周期（2017）", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "PolId=w01018;CstartTime=000000;CTime=2", "2017 附录 C：PolId、CstartTime、CTime"),
            new("3017-2017-down", 3017, "提取采样时间周期（2017）", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithResponse,
                "PolId=w01018", "2017 上位机下发：PolId；现场机回同名 3017 + CstartTime/CTime"),
            new("3017-2017-up", 3017, "上传采样时间周期（2017）", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "PolId=w01018;CstartTime=000000;CTime=2", "2017 附录 C.36：PolId、CstartTime、CTime"),

            // ===== 上位机下发命令（表 12 左列）：仅作协议参考，现场机不主动发送 =====
            new("1000", 1000, "设置超时时间及重发次数", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "OverTime=5;ReCount=3", "上位机下发：OverTime、ReCount"),
            new("1002", 1002, "设置数采仪 MN 编码", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "i23005-Info=6970000000001ABCDEFG1234", "上位机下发：i23005-Info"),
            new("1011", 1011, "提取现场机时间", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithResponse,
                "PolId={PolId}", "上位机下发：PolId（可选）；现场机回同名 1011 + SystemTime"),
            new("1012", 1012, "设置现场机时间", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "PolId={PolId};SystemTime={Now14}", "上位机下发：PolId（可选）;SystemTime"),
            new("1014-down", 1014, "上位机下发新密钥", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "SKCreateTime={Now17},NewSK={NewSK}", "上位机下发：SKCreateTime,NewSK；NewSK 为 16 位字母数字，旧密钥加密，回 9011+9012"),
            new("1061", 1061, "提取实时数据间隔", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithResponse,
                string.Empty, "上位机下发：请求 CP 为空；现场机回同名 1061 + RtdInterval"),
            new("1062", 1062, "设置实时数据间隔", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "RtdInterval=30", "上位机下发：RtdInterval"),
            new("1063", 1063, "提取分钟数据间隔", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithResponse,
                string.Empty, "上位机下发：请求 CP 为空；现场机回同名 1063 + MinInterval"),
            new("1064", 1064, "设置分钟数据间隔", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "MinInterval=10", "上位机下发：MinInterval"),
            new("1072", 1072, "设置现场机访问密码", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "NewPW=654321", "上位机下发：NewPW"),
            new("2011-request", 2011, "取污染物实时数据", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                string.Empty, "上位机下发：请求 CP 为空；现场机只回 9011+9012"),
            new("2012", 2012, "停止上传污染物实时数据", CommandDirection.UpstreamToDevice, CommandFlow.NotifyOnly,
                string.Empty, "上位机下发：CP 为空；现场机回 9013"),
            new("2013-request", 2013, "取原始监测数据（周期性）", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithDataUpload,
                "BeginTime={BeginHour};EndTime={EndHour}", "上位机下发：BeginTime;EndTime"),
            new("2021-request", 2021, "取设备运行状态数据", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                string.Empty, "上位机下发：请求 CP 为空"),
            new("2022", 2022, "停止上传设备运行状态数据", CommandDirection.UpstreamToDevice, CommandFlow.NotifyOnly,
                string.Empty, "上位机下发：CP 为空"),
            new("2031-request", 2031, "取污染物日历史数据", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithDataUpload,
                "BeginTime={BeginHour};EndTime={EndHour}", "上位机下发：BeginTime;EndTime"),
            new("2041-request", 2041, "取设备运行时间日历史数据", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithDataUpload,
                "BeginTime={BeginHour};EndTime={EndHour}", "上位机下发：BeginTime;EndTime"),
            new("2051-request", 2051, "取污染物分钟历史数据", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithDataUpload,
                "BeginTime={BeginHour};EndTime={EndHour}", "上位机下发：BeginTime;EndTime"),
            new("2052-request", 2052, "取噪声单次测量数据", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithDataUpload,
                "BeginTime={BeginHour};EndTime={EndHour}", "上位机下发：BeginTime;EndTime"),
            new("2061-request", 2061, "取污染物小时历史数据", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithDataUpload,
                "BeginTime={BeginHour};EndTime={EndHour}", "上位机下发：BeginTime;EndTime；C.55~C.58 分包示例"),
            new("2062-request", 2062, "取自动标样核查（校准）数据", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithDataUpload,
                "BeginTime={BeginHour};EndTime={EndHour}", "上位机下发：BeginTime;EndTime"),
            new("3011", 3011, "零点（量程）校准与调整", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "PolId={PolId},CalibrationType=0", "上位机下发：PolId,CalibrationType"),
            new("3012", 3012, "即时采样", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "PolId={PolId}", "上位机下发：PolId"),
            new("3013", 3013, "启动清洗/反吹", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "PolId={PolId}", "上位机下发：PolId"),
            new("3018", 3018, "提取出样时长", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithResponse,
                "PolId={PolId}", "上位机下发：现场机回同名 3018 + Stime"),
            new("3019", 3019, "提取设备唯一标识", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithResponse,
                "PolId={PolId}", "上位机下发：现场机回同名 3019 + SN"),
            new("3020-info", 3020, "提取现场机信息", CommandDirection.UpstreamToDevice, CommandFlow.RequestWithResponse,
                "PolId={PolId};InfoId=i11001;BeginTime={Now14},EndTime={Now14}", "上位机下发：现场机回同名 3020 + i11001-Info"),
            new("3021", 3021, "设置现场机参数", CommandDirection.UpstreamToDevice, CommandFlow.RequestOnly,
                "PolId={PolId};InfoId=i13004;i13004-Info=168.0", "上位机下发：PolId;InfoId;i13004-Info"),

            // ===== 现场机上行命令（表 12 右列）：本模拟器可主动发送 =====
            new("1001", 1001, "上传数采仪硬件序号", CommandDirection.DeviceToUpstream, CommandFlow.NotifyOnly,
                "i23005-Info=6970000000001ABCDEFG1234;i23006-Info=A800200A8C6D;i23007-Info=E86A643C7BBC;i23008-Info=A763742C1AE1",
                "现场机上发：i23005~i23008-Info；上位机回 9013"),
            new("1011-upload", 1011, "上传现场机时间", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "SystemTime={Now14}", "现场机上发：SystemTime（可选带 PolId）"),
            new("1013", 1013, "现场机时间校准请求", CommandDirection.DeviceToUpstream, CommandFlow.NotifyOnly,
                "PolId={PolId}", "现场机上发：PolId（可选）；上位机回 9013"),
            new("1014-up", 1014, "现场机获取新密钥", CommandDirection.DeviceToUpstream, CommandFlow.NotifyOnly,
                "SKCreateTime={Now17}", "固定 CP：SKCreateTime（当前密钥创建时间）；旧密钥加密，上位机回 9013"),
            new("1061-upload", 1061, "上传实时数据间隔", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "RtdInterval=30", "现场机上发：RtdInterval"),
            new("1063-upload", 1063, "上传分钟数据间隔", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "MinInterval=10", "现场机上发：MinInterval"),
            new("2011-upload", 2011, "上传污染物实时数据", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "DataTime={Now14};w19102-Rtd=66;w01001-Rtd=7.1,w01001-Flag=N", "标准 CP：DataTime 及 xxxxxx-Rtd；按 Flag.D 回 9014", AllowPointInsertion: true),
            new("2013-upload", 2013, "上传原始监测数据（周期性）", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "DataTime={BeginHour};w01018-SampleTime={Now14},w01018-Avg=17.5,w01018-Flag=N", "标准 CP：DataTime 及 xxxxxx-SampleTime/Avg/Flag", AllowPointInsertion: true),
            new("2021-upload", 2021, "上传设备运行状态数据", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "DataTime={Now14};SB1-RS=1;SB2-RS=0", "标准 CP：DataTime 及 SBn-RS", AllowPointInsertion: true),
            new("2031-upload", 2031, "上传污染物日数据", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "DataTime={BeginHour};w01018-Cou=2142.0,w01018-Avg=40.1,w01018-Flag=N", "标准 CP：DataTime 及 xxxxxx-Cou/Avg/Flag", AllowPointInsertion: true),
            new("2041-upload", 2041, "上传设备运行时间日数据", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "DataTime={BeginHour};SB1-RT=1.1;SB2-RT=2.1", "标准 CP：DataTime 及 SBn-RT", AllowPointInsertion: true),
            new("2051-upload", 2051, "上传污染物分钟数据", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "DataTime={BeginHour};a00000-Min=16.4,a00000-Avg=17.5,a00000-Max=20.1,a00000-Flag=N", "标准 CP：DataTime 及 xxxxxx-Min/Avg/Max/Flag", AllowPointInsertion: true),
            new("2052-upload", 2052, "上传噪声声级单次测量数据", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "DataTime={Now14};L5-Data=53.0;L10-Data=53.0;Leq-Data=50.0", "标准 CP：DataTime 及 L5/L10/Leq-Data", AllowPointInsertion: true),
            new("2061-upload", 2061, "上传污染物小时数据", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "DataTime={BeginHour};w00000-Cou=63.0,w00000-Avg=17.5,w00000-Flag=N", "标准 CP：DataTime 及 xxxxxx-Cou/Avg/Flag", AllowPointInsertion: true),
            new("2062-upload", 2062, "上传自动标样核查（校准）数据", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "DataTime={Now14};w01018-SampleRd=12.5,w01018-StandardValue=12,w01018-ResultType=1", "标准 CP：SampleRd/StandardValue/ResultType", AllowPointInsertion: true),
            new("2081", 2081, "上传数采仪开机时间", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "DataTime={Now14};RestartTime={Now14}", "标准 CP：DataTime;RestartTime"),
            new("2111", 2111, "上传炉膛温度 5min 均值", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "DataTime={Now14};a01901-Avg=868", "标准 CP：DataTime;a01901-Avg", AllowPointInsertion: true),
            new("3015", 3015, "上传留样信息", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                string.Empty, "现场机上发：单次留样结果信息（附录 C 未给固定字段，可编辑）", IsFixedCp: false),
            new("3018-upload", 3018, "上传出样时长", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "PolId={PolId};Stime=40", "现场机上发：PolId;Stime"),
            new("3019-upload", 3019, "上传设备唯一标识", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "PolId={PolId};{PolId}-SN=6970000000001ABCDEFG1234", "现场机上发：PolId;xxxxxx-SN"),
            new("3020-upload", 3020, "上传现场机信息", CommandDirection.DeviceToUpstream, CommandFlow.DataUpload,
                "DataTime={Now14};i11001-Info=//清洗管路//", "现场机上发：DataTime;InfoId-Info（日志须小于 890 字节）"),
            new("9015", 9015, "心跳包", CommandDirection.DeviceToUpstream, CommandFlow.Interactive,
                string.Empty, "CP 为空；按 Flag.D 回 9013")
        };

        var covered = list.Select(v => v.Cn).ToHashSet();
        foreach (var spec in CommandRegistry.All.Where(s => !covered.Contains(s.Code)))
        {
            var flow = spec.Reply switch
            {
                ReplyPolicy.QnRtn9011 => CommandFlow.RequestOnly,
                ReplyPolicy.Notify9013 => CommandFlow.NotifyOnly,
                ReplyPolicy.DataRtn9014 => CommandFlow.DataUpload,
                _ => CommandFlow.Interactive
            };
            list.Add(new CommandCpVariant(spec.Code.ToString(), spec.Code, spec.Name, spec.Direction, flow,
                string.Empty, $"{spec.Name}（标准附录 C 未给出固定 CP，可自行编辑）", IsFixedCp: false));
        }

        return list.OrderBy(v => v.Cn).ThenBy(v => v.Id, StringComparer.Ordinal).ToArray();
    }
}
