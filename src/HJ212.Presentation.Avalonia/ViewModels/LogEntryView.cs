using System.Windows.Input;
using HJ212.Application.Ports;
using HJ212.Domain.Commands;
using HJ212.Domain.Protocol;
using HJ212.Domain.Simulation;

namespace HJ212.Presentation.Avalonia.ViewModels;

/// <summary>日志卡片中的一条字段（协议头元数据或 CP 数据段拆解）。</summary>
public sealed record LogField(string Name, string Value, string? Note = null)
{
    /// <summary>带全角括号的补充说明；无说明时为空串，绑定后不显示空括号。</summary>
    public string NoteWithParens => string.IsNullOrEmpty(Note) ? string.Empty : $"（{Note}）";
}

/// <summary>
/// 把一条 LogEntry 解析为「完整帧 + 业务解析 + 协议头元数据 + 数据段拆解」四段结构，
/// 供卡片式日志展示与逐条复制。只做展示解析，不改动协议数据本身。
/// </summary>
public sealed class LogEntryView
{
    /// <summary>CP 字段中文说明（含点位后缀），用于「英文名（中文） = 值」的展示格式。</summary>
    private static readonly Dictionary<string, string> CpFieldNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DataTime"] = "数据时间",
        ["RestartTime"] = "开机时间",
        ["SysTime"] = "系统时间",
        ["SystemTime"] = "系统时间",
        ["SKCreateTime"] = "密钥创建时间",
        ["NewSK"] = "新密钥",
        ["PolId"] = "测点编码",
        ["Rtd"] = "实时值",
        ["Min"] = "最小值",
        ["Max"] = "最大值",
        ["Avg"] = "平均值",
        ["Cou"] = "累计值",
        ["WcAvg"] = "工况流量(标态)均值",
        ["RawAvg"] = "原始均值",
        ["RS"] = "运行状态",
        ["RT"] = "超时/时限",
        ["State"] = "状态",
        ["Flag"] = "状态标志",
        ["SampleTime"] = "采样时间",
        ["SampleRd"] = "采样读数",
        ["StandardValue"] = "标准值",
        ["ResultType"] = "结果类型",
        ["ReportTime"] = "上报时间",
        ["Info"] = "信息内容",
        ["QnRtn"] = "请求应答码",
        ["ExeRtn"] = "执行应答码",
        ["DataRtn"] = "数据应答码"
    };

    /// <summary>数据标记（Flag）取值说明，HJ 212 附录 C 的监测数据状态位。</summary>
    private static readonly Dictionary<string, string> DataFlagMeanings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["N"] = "正常运行/数据有效",
        ["S"] = "超标/异常",
        ["F"] = "故障",
        ["D"] = "数据无效",
        ["M"] = "维护/校准",
        ["B"] = "数据补传"
    };

    /// <summary>点位编码 → 中文名称（复用附录 B 点位库，按编码精确查找）。</summary>
    private static string? PointName(string code) =>
        MonitoringPointCatalog.All.FirstOrDefault(p =>
            string.Equals(p.Code, code, StringComparison.OrdinalIgnoreCase)).Name is { Length: > 0 } name
            ? name
            : null;

    public LogEntryView(LogEntry entry, ICommand? copyCommand = null, bool showDetails = true)
    {
        Entry = entry;
        CopyCommand = copyCommand;
        ShowDetails = showDetails;
        HeaderFields = ParseHeader();
        CpFields = ParseCp();
        CopyText = BuildCopyText();
    }

    public LogEntry Entry { get; }

    /// <summary>指向主 ViewModel 的逐条复制命令，由 XAML 直接绑定到卡片自身。</summary>
    public ICommand? CopyCommand { get; }

    /// <summary>是否显示协议头/CP 拆解（简洁模式下为 false）。</summary>
    public bool ShowDetails { get; }

    public string TimeText => Entry.Time.ToString("HH:mm:ss.fff");

    public string DirectionText => Entry.Direction switch
    {
        LogDirection.Sent => "发送 >>",
        LogDirection.Received => "接收 <<",
        LogDirection.Error => "错误",
        _ => "系统"
    };

    /// <summary>卡片主行的完整线路帧；错误/信息类条目没有帧时退回到说明文本。</summary>
    public string FrameText => string.IsNullOrEmpty(Entry.Raw) ? Entry.Plain : Entry.Raw;

    /// <summary>本条是否注入了故障，驱动日志卡片的橙色「注入故障」标记。</summary>
    public bool HasInjection => !string.IsNullOrEmpty(Entry.Injection);

    /// <summary>注入故障的展示文本。</summary>
    public string InjectionText => $"注入故障：{Entry.Injection}";

    /// <summary>仅对发送帧标注 CRC 失败（错误/信息类日志的 CrcOk=false 不是校验问题）。</summary>
    public bool ShowCrcFailure => Entry.Direction == LogDirection.Sent && !Entry.CrcOk;

    /// <summary>是否有任一状态徽标，避免无徽标时仍占用一整行。</summary>
    public bool HasBadge => HasInjection || ShowCrcFailure;

    public string BusinessTitle => Entry.Cn > 0 ? $"{Entry.CnName}（CN={Entry.Cn}）" : Entry.CnName;

    public string BusinessDetail
    {
        get
        {
            if (Entry.Direction == LogDirection.Error)
                return string.IsNullOrEmpty(Entry.Plain) ? "解析/网络异常" : Entry.Plain;
            if (Entry.Cn <= 0) return string.IsNullOrEmpty(Entry.Plain) ? "系统事件" : Entry.Plain;
            var spec = CommandRegistry.Find(Entry.Cn);
            if (spec is null) return "未注册命令，按原始字段解析";
            var flow = spec.Direction switch
            {
                CommandDirection.UpstreamToDevice => "平台上位机下发",
                CommandDirection.DeviceToUpstream => "现场机上报",
                _ => "双向交互"
            };
            var reply = spec.Reply switch
            {
                ReplyPolicy.QnRtn9011 => "QN_RTN 9011 应答",
                ReplyPolicy.Notify9013 => "EXE_RTN 9013 应答",
                ReplyPolicy.DataRtn9014 => "DATA_RTN 9014 应答",
                _ => "无需应答"
            };
            return $"{flow} · {reply}{(spec.RequiresEncryption ? " · 数据段加密" : string.Empty)}";
        }
    }

    /// <summary>解析失败的结构化诊断文本（失败阶段、CRC 值对比、可能原因等）。</summary>
    public string Diagnostic => Entry.Diagnostic ?? string.Empty;

    public bool HasDiagnostic => !string.IsNullOrEmpty(Entry.Diagnostic);

    public IReadOnlyList<string> DiagnosticLines => string.IsNullOrEmpty(Entry.Diagnostic)
        ? []
        : Entry.Diagnostic.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    public IReadOnlyList<LogField> HeaderFields { get; }

    public IReadOnlyList<LogField> CpFields { get; }

    public bool HasHeader => HeaderFields.Count > 0;

    public bool HasCp => CpFields.Count > 0;

    /// <summary>整条卡片的纯文本，供「复制本条」使用。</summary>
    public string CopyText { get; }

    private IReadOnlyList<LogField> ParseHeader()
    {
        var text = Entry.Plain ?? string.Empty;
        var cpIndex = text.IndexOf(";CP=&&", StringComparison.Ordinal);
        var header = cpIndex >= 0 ? text[..cpIndex] : text;
        var fields = SplitFields(header);

        var list = new List<LogField>();
        if (fields.TryGetValue("QN", out var qn))
        {
            var note = TryFormatTime(qn, "yyyyMMddHHmmssfff") is { } t ? $"时间点：{t}" : null;
            list.Add(new LogField("请求序列号（QN）", qn, note));
        }
        if (fields.TryGetValue("ST", out var st))
        {
            var code = st.Length == 1 ? "0" + st : st;
            list.Add(new LogField("系统类型（ST）", $"{st}（{StCatalog.DisplayName(code)}）"));
        }
        if (fields.TryGetValue("MN", out var mn))
            list.Add(new LogField("设备标识（MN）", mn));
        if (fields.TryGetValue("PW", out var pw))
            list.Add(new LogField("访问密码（PW）", pw));
        if (fields.TryGetValue("Flag", out var flagText) && byte.TryParse(flagText, out var flagValue))
        {
            var flag = new Flag(flagValue);
            list.Add(new LogField("设备版本", Flag.Versions.NameOf(flag.Version) + "版"));
            var cipher = Entry.Raw?.Contains("{0x", StringComparison.Ordinal) == true ? "密文传输" : "明文传输";
            var fragment = flag.HasFragment ? "有分包" : "无分包";
            var reply = flag.NeedReply ? "需应答" : "无需应答";
            list.Add(new LogField("传输标志（Flag）", $"{flagValue}（{cipher} | {fragment} | {reply}）"));
        }
        if (fields.TryGetValue("PNUM", out var pnum) && fields.TryGetValue("PNO", out var pno))
            list.Add(new LogField("分包信息", $"第 {pno} / {pnum} 包"));
        if (fields.ContainsKey("RF"))
            list.Add(new LogField("补传标记（RF）", "1（补传）"));
        return list;
    }

    private IReadOnlyList<LogField> ParseCp()
    {
        var text = Entry.Plain ?? string.Empty;
        var marker = ";CP=&&";
        var start = text.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return [];
        start += marker.Length;
        // 向后查找 CP 真正的结束标记；不能用 LastIndexOf(.., start)，那会从 start 往前找，
        // 命中 ";CP=&&" 自身的前半部分，导致尾部 "&&" 残留并与下一字段粘连。
        var end = text.IndexOf("&&", start, StringComparison.Ordinal);
        var body = end > start ? text[start..end] : text[start..];

        var list = new List<LogField>();
        // HJ212 中 CP 内字段以逗号分隔，部分命令（如 1014/2061）也用分号分组，两种均合法。
        foreach (var part in body.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0) continue;
            var name = part[..eq].Trim();
            var value = part[(eq + 1)..].Trim();
            // 展示名：
            //   普通字段 → DataTime（数据时间）
            //   点位字段 → a00000-Min（废气流量 - 最小值）：点位中文名 + 后缀中文名
            //   未知字段 → 保留原英文名
            var dash = name.LastIndexOf('-');
            var suffix = dash >= 0 ? name[(dash + 1)..] : name;
            var suffixCn = CpFieldNames.TryGetValue(name, out var direct) ? direct
                : CpFieldNames.TryGetValue(suffix, out var bySuffix) ? bySuffix : null;
            string display;
            if (dash <= 0)
                display = suffixCn is null ? name : $"{name}（{suffixCn}）";
            else
            {
                var pointCn = PointName(name[..dash]);
                display = pointCn is not null && suffixCn is not null
                    ? $"{name}（{pointCn} - {suffixCn}）"
                    : $"{name}（{pointCn ?? suffixCn ?? suffix}）";
            }
            // 时间类字段：值本身替换为格式化后的可读时间（如 2026-11-25 15:34:14），
            // 与截图 target 效果一致；原始数字在上方「完整帧」中已可见，不重复展示。
            var formatted = TryFormatTime(value, "yyyyMMddHHmmss")
                         ?? TryFormatTime(value, "yyyyMMddHHmmssfff");
            // 数据标记字段：值后附中文状态说明（如 N → N（正常运行/数据有效））。
            var note = suffix.Equals("Flag", StringComparison.OrdinalIgnoreCase)
                       && DataFlagMeanings.TryGetValue(value, out var flagCn)
                ? flagCn
                : null;
            list.Add(new LogField(display, formatted ?? value, note));
        }
        return list;
    }

    private static Dictionary<string, string> SplitFields(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0) continue;
            result[part[..eq]] = part[(eq + 1)..];
        }
        return result;
    }

    private static string? TryFormatTime(string value, string format) =>
        DateTime.TryParseExact(value, format, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var dt)
            ? dt.ToString("yyyy-MM-dd HH:mm:ss")
            : null;

    /// <summary>
    /// 与「通信收发日志」卡片同源的结构化纯文本，供「报文解析」页复用，
    /// 保证两处字段命名、括号说明与分组格式完全一致。
    /// </summary>
    public string BuildParseResultText(string? crcHex = null)
    {
        var sb = new System.Text.StringBuilder();
        if (Entry.Cn > 0)
            sb.AppendLine($"业务解析：{BusinessTitle}  {BusinessDetail}");
        sb.AppendLine("【协议头元数据】");
        foreach (var f in HeaderFields)
            sb.AppendLine($"• {f.Name}：{f.Value}{f.NoteWithParens}");
        sb.AppendLine("【数据段拆解（CP）】");
        if (HasCp)
        {
            foreach (var f in CpFields)
                sb.AppendLine($"• {f.Name} = {f.Value}{f.NoteWithParens}");
        }
        else
        {
            sb.AppendLine("  （无 CP 数据段）");
        }
        if (!string.IsNullOrEmpty(crcHex))
            sb.AppendLine($"CRC 校验：{crcHex}（通过）");
        return sb.ToString();
    }

    private string BuildCopyText()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"[{Entry.Time:yyyy-MM-dd HH:mm:ss.fff}] {DirectionText}  {BusinessTitle}");
        if (!string.IsNullOrEmpty(FrameText)) sb.AppendLine("完整帧：" + FrameText);
        sb.AppendLine("业务解析：" + BusinessDetail);
        if (HasHeader)
        {
            sb.AppendLine("【协议头元数据】");
            foreach (var f in HeaderFields)
                sb.AppendLine($"  · {f.Name}：{f.Value}{(f.Note is null ? string.Empty : $"（{f.Note}）")}");
        }
        if (HasDiagnostic)
        {
            sb.AppendLine("【失败诊断】");
            foreach (var line in DiagnosticLines)
                sb.AppendLine("  · " + line);
        }
        if (HasCp)
        {
            sb.AppendLine("【数据段拆解（CP）】");
            foreach (var f in CpFields)
                sb.AppendLine($"  · {f.Name} = {f.Value}{(f.Note is null ? string.Empty : $"（{f.Note}）")}");
        }
        if (!string.IsNullOrEmpty(Entry.Fragment)) sb.AppendLine("分包：" + Entry.Fragment);
        if (!string.IsNullOrEmpty(Entry.Injection)) sb.AppendLine("注入：" + Entry.Injection);
        sb.AppendLine($"CRC：{(Entry.CrcOk ? "通过" : "失败")}");
        return sb.ToString();
    }
}
