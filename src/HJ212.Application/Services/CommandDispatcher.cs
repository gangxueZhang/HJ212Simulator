using System.Text.RegularExpressions;
using HJ212.Application.Ports;
using HJ212.Domain.Commands;
using HJ212.Domain.Protocol;
using HJ212.Domain.Session;
using HJ212.Domain.Simulation;

namespace HJ212.Application.Services;

/// <summary>
/// 命令分发器：按 HJ 212—2025 附录 C 的请求/应答示例生成 9011、同 CN 响应、数据上传、9012、9013。
/// 关键约定：901x 使用原请求 QN；9014 使用数据报文 QN；ST=91；9013/9014 的 CP 为空。
/// </summary>
public sealed class CommandDispatcher(IClock clock, ISessionStore sessions, ITraceLog log)
{
    private static readonly int[] HistoricalUploadCns = [2013, 2031, 2041, 2051, 2061];
    private static readonly int[] ResponseCns = [1011, 1061, 1063, 3018, 3019, 3020];
    private static readonly Regex PolIdPlaceholder = new(@"\{PolId(?::(?<default>[^}]*))?\}", RegexOptions.Compiled);
    private const string FallbackPolId = "w01018";

    /// <summary>
    /// 历史数据上传 CP 工厂：由界面注入，使 2013/2031/2041/2051/2061 的上传数据复用「报文参数构造」页 CP。
    /// 参数为请求 CN，返回数据区文本（可为分包前的完整 CP）；null 时沿用内置 ValueGenerator 生成（兼容无界面调用）。
    /// </summary>
    public Func<int, string>? DataUploadCpFactory { get; set; }

    /// <summary>最近一次 1014 密钥更新的 SKCreateTime，供会话按帧 MN 写入独立密钥槽（不用 Station 的时间张冠李戴）。</summary>
    public DateTimeOffset? LastKeyCreatedAt { get; private set; }

    public DispatchResult Dispatch(Packet request, Station station, SimulatorSettings settings)
    {
        var version = settings.ProtocolVersion;
        var spec = CommandRegistry.Find(request.Cn.Value);
        var isInteractive = request.Cn.Value is 9011 or 9012 or 9013 or 9014;
        if (spec is null || (!isInteractive &&
            !CommandVersionCatalog.SupportsUpstreamToDevice(version, request.Cn.Value)))
            return new DispatchResult(
                [new OutboundMessage(Build(9011, "QnRtn=8", station, version, request.Qn.Value))],
                $"当前版本 {Flag.Versions.NameOf(version)} 不支持该 CN 或方向，返回 QnRtn=8", false);

        if (isInteractive)
            return HandleInteractive(request, station, settings);

        if (request.Password.Value != station.Password.Value)
            return new DispatchResult(
                [new OutboundMessage(Build(9011, "QnRtn=3", station, version, request.Qn.Value))],
                "PW 校验失败，QnRtn=3（标准表 9）", false);
        if (request.Mn.Value != station.Mn.Value)
            return new DispatchResult(
                [new OutboundMessage(Build(9011, "QnRtn=4", station, version, request.Qn.Value))],
                "MN 校验失败，QnRtn=4（标准表 9）", false);

        var flow = ResolveFlow(request, spec, version);
        var interaction = new Interaction(request.Qn.Value, request.Cn.Value, needDataAck: false);
        sessions.Save(interaction);
        var messages = new List<OutboundMessage>();

        if (flow == CommandFlow.NotifyOnly)
        {
            messages.Add(new OutboundMessage(Build(9013, string.Empty, station, version, request.Qn.Value)));
            var notifyNote = $"{spec.Name}：已回 9013（CP 空）";
            // 通知类请求当场回 9013 即结束，不会再有 9013/9014 回来关联本交互，立即清理避免永久滞留。
            sessions.Remove(request.Qn.Value);
            WriteLog(request, spec, notifyNote);
            return new DispatchResult(messages, notifyNote);
        }

        interaction.QnAckSent();
        messages.Add(new OutboundMessage(Build(9011, "QnRtn=1", station, version, request.Qn.Value)));

        var note = BuildCommandResponse(request, station, settings, interaction, messages, clock.Now, flow);

        // 无待应答分包时立即回 9012；有 9014 等待时由 HandleInteractive 在最后一包后回。
        if (!interaction.PendingExeRtn && interaction.SentFragments >= interaction.PendingFragments.Count)
        {
            interaction.ExeRtnSent();
            interaction.Complete();
            messages.Add(new OutboundMessage(
                Build(9012, $"ExeRtn={interaction.ExecutionResult}", station, version, request.Qn.Value)));
            // 已终态：后续不会再有 9014 关联，立即移除，避免 PurgeExpired 永不清理的滞留。
            sessions.Remove(request.Qn.Value);
        }

        WriteLog(request, spec, note);
        return new DispatchResult(messages, note);
    }

    private DispatchResult HandleInteractive(Packet request, Station station, SimulatorSettings settings)
    {
        var interaction = sessions.Get(request.Qn.Value) ?? sessions.GetByDataQn(request.Qn.Value);
        var note = request.Cn.Value switch
        {
            9011 => "收到请求应答",
            9012 => "收到执行结果应答",
            9013 => "收到通知应答",
            9014 => "收到数据应答",
            _ => "收到交互应答"
        };

        if (interaction is null)
            return new DispatchResult([], note + "（无匹配交互）");

        if (request.Cn.Value == 9014)
        {
            // 重复 9014（DuplicateFrame 故障注入）只登记一次，避免提前发下一包/掩盖丢包。
            var firstAck = interaction.FragmentAcknowledged(request.Qn.Value);
            var messages = new List<OutboundMessage>();
            if (!firstAck)
                return new DispatchResult(messages, "重复 9014 已忽略（该数据 QN 已应答）");
            if (interaction.AcknowledgedFragments >= interaction.SentFragments)
            {
                if (interaction.NextFragment() is { } next)
                {
                    messages.Add(new OutboundMessage(next, IsFragment: true));
                    note = $"数据分包 {interaction.SentFragments}/{interaction.PendingFragments.Count} 已发，等待 9014";
                }
                else
                {
                    if (interaction.PendingExeRtn)
                    {
                        interaction.PendingExeRtn = false;
                        interaction.ExeRtnSent();
                        messages.Add(new OutboundMessage(Build(9012,
                            $"ExeRtn={interaction.ExecutionResult}", station, settings.ProtocolVersion,
                            interaction.RequestQn)));
                    }
                    interaction.Complete();
                    sessions.Remove(interaction.RequestQn);
                    note = "全部分包已应答，交互完成";
                }
            }
            else
            {
                note = $"等待其余分包应答（{interaction.AcknowledgedFragments}/{interaction.SentFragments}）";
            }
            return new DispatchResult(messages, note);
        }

        // 9013 用于现场机主动发起的 1014 获取新密钥、1001 硬件序号、心跳等通知的结束应答。
        // 通知类交互 needDataAck=false（可能已 TrackSentPacket 处于 DataUploading），不应只认 Idle。
        if (request.Cn.Value == 9013 && !interaction.NeedDataAck)
        {
            interaction.Complete();
            sessions.Remove(interaction.RequestQn);
            note += "，交互完成";
        }
        return new DispatchResult([], note);
    }

    private static CommandFlow ResolveFlow(Packet request, CommandSpec spec, int version)
    {
        // 1014 虽注册为上位机下发 CN，但附录 C 同时存在“现场机获取新密钥”请求；
        // 必须先按 NewSK 区分，否则目录中的下发变体会把获取请求误判为 9011+9012。
        if (request.Cn.Value == 1014)
            return HasField(request.Cp, "NewSK") ? CommandFlow.RequestOnly : CommandFlow.NotifyOnly;

        // 其余命令先按“版本 + 上位机下发方向”解析；同 CN 在其他版本/方向可能具有完全不同的流程。
        if (CommandCpCatalog.FirstUpstreamForVersion(version, request.Cn.Value) is { } variant)
            return variant.Flow;

        if (HistoricalUploadCns.Contains(request.Cn.Value)) return CommandFlow.RequestWithDataUpload;
        if (ResponseCns.Contains(request.Cn.Value)) return CommandFlow.RequestWithResponse;
        if (spec.Reply == ReplyPolicy.Notify9013 || spec.Reply == ReplyPolicy.DataRtn9014)
            return CommandFlow.NotifyOnly;
        return CommandFlow.RequestOnly;
    }

    private string BuildCommandResponse(
        Packet request, Station station, SimulatorSettings settings, Interaction interaction,
        List<OutboundMessage> messages, DateTimeOffset now, CommandFlow flow)
    {
        var version = settings.ProtocolVersion;
        var requestedPolId = ExtractField(request.Cp, "PolId");
        var polId = string.IsNullOrWhiteSpace(requestedPolId) ? FallbackPolId : requestedPolId!.Trim();
        switch (request.Cn.Value)
        {
            case 1011:
                messages.Add(new OutboundMessage(Build(1011,
                    $"PolId={polId};SystemTime={now:yyyyMMddHHmmss}", station, version, request.Qn.Value)));
                return "返回现场机时间（SystemTime）";

            case 1061:
                messages.Add(new OutboundMessage(Build(1061,
                    $"RtdInterval={station.Sampling.RtdInterval}", station, version, request.Qn.Value)));
                return "返回实时数据间隔（RtdInterval）";

            case 1063:
                messages.Add(new OutboundMessage(Build(1063,
                    $"MinInterval={station.Sampling.MinInterval}", station, version, request.Qn.Value)));
                return "返回分钟数据间隔（MinInterval）";

            case 3018:
                messages.Add(new OutboundMessage(Build(3018,
                    RenderResponseCp(settings.ResponseCp3018, SimulatorSettings.DefaultResponseCp3018, requestedPolId, now),
                    station, version, request.Qn.Value)));
                return "返回出样时长（Stime）";

            case 3019:
                messages.Add(new OutboundMessage(Build(3019,
                    RenderResponseCp(settings.ResponseCp3019, SimulatorSettings.DefaultResponseCp3019, requestedPolId, now),
                    station, version, request.Qn.Value)));
                return "返回设备唯一标识（SN）";

            case 3020:
                messages.Add(new OutboundMessage(Build(3020,
                    RenderResponseCp(settings.ResponseCp3020, SimulatorSettings.DefaultResponseCp3020, requestedPolId, now),
                    station, version, request.Qn.Value)));
                return "返回现场机信息（InfoId）";

            case 1014:
                return HandleKeyUpdate(request, station, settings, interaction, now);

            default:
                if (flow == CommandFlow.RequestWithDataUpload)
                    return BuildDataUpload(request, station, settings, interaction, messages, now);
                if (flow == CommandFlow.RequestWithResponse &&
                    CommandCpCatalog.FirstFieldDeviceFor(request.Cn.Value, version) is { } response)
                {
                    messages.Add(new OutboundMessage(Build(request.Cn.Value,
                        response.RenderCp(now, st: station.St.Value), station, version, request.Qn.Value)));
                    return $"返回{response.Name}（{version switch { 0 => "2005", 1 => "2017", _ => "2025" }} 模板）";
                }
                return $"命令 {request.Cn.Value} {CommandRegistry.Get(request.Cn.Value).Name} 已记录";
        }
    }

    private string HandleKeyUpdate(
        Packet request, Station station, SimulatorSettings settings, Interaction interaction, DateTimeOffset now)
    {
        var newKey = ExtractField(request.Cp, "NewSK");
        if (string.IsNullOrEmpty(newKey) || newKey.Length != 16 || newKey.Any(c => !char.IsAsciiLetterOrDigit(c)))
        {
            interaction.ExecutionResult = "2";
            return "NewSK 非法（须为 16 位字母或数字），密钥未更新，ExeRtn=2";
        }

        var createdText = ExtractField(request.Cp, "SKCreateTime");
        var createdAt = DateTimeOffset.TryParseExact(createdText, "yyyyMMddHHmmssfff",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var parsed) ? parsed : now;
        station.Keys.Update(newKey, createdAt);
        LastKeyCreatedAt = createdAt;
        // 1014 本身用旧密钥传输；更新后，后续 2000~2999/3020 立即改用新密钥。
        // 只改运行时 Key，不动 InitialKey——保证重连后未更新密钥的 MN 仍用各自原密钥。
        settings.SetRuntimeKey(newKey);
        return "密钥已更新（日志不显示密钥明文），后续数据报文使用新密钥";
    }

    private string BuildDataUpload(
        Packet request, Station station, SimulatorSettings settings, Interaction interaction,
        List<OutboundMessage> messages, DateTimeOffset now)
    {
        if (settings.DropData) return "按故障配置丢弃数据报文（模拟丢包）";

        var beginTime = ExtractField(request.Cp, "BeginTime") ?? now.ToString("yyyyMMddHHmmss");
        var isRaw = request.Cn.Value == 2013;
        // 统一数据源：界面注入工厂时，历史数据上传 CP 直接取「报文参数构造」页内容；
        // 工厂返回的 CP 不再覆盖 DataTime（构造页数据为真相源，即使为空也原样使用）。
        // 未注入时才沿用内置因子清单生成（兼容无界面测试/程序化调用）。
        string? cp = null;
        if (DataUploadCpFactory is not null)
        {
            cp = (DataUploadCpFactory(request.Cn.Value) ?? string.Empty).Trim();
            if (cp.StartsWith("CP=&&", StringComparison.Ordinal)) cp = cp[5..];
            if (cp.EndsWith("&&", StringComparison.Ordinal)) cp = cp[..^2];
        }
        if (cp is null)
        {
            cp = ValueGenerator.BuildCp(station, now,
                includeMinMax: request.Cn.Value != 2011,
                includeSampleTime: isRaw,
                cumulativeMinutes: request.Cn.Value switch
                {
                    2031 => 1440, // 日数据
                    2041 => 1440,
                    2051 => 1,    // 分钟数据
                    _ => 60       // 小时数据/原始数据
                });
            cp = ReplaceField(cp, "DataTime", beginTime);
        }

        // 数据报文 QN 用单调分配器并为分包预留毫秒空间，避免相邻请求/分包撞号导致 9014 关联错交互。
        var reserveMs = 1024; // 覆盖分包在源 QN 上顺延的 100+序号空间，避免下一请求的数据 QN 撞上分包 QN
        var source = new Packet(
            flag: Flag.Create(version: settings.ProtocolVersion, needReply: settings.DataUploadNeedAck),
            qn: Qn.Unique(now, reserveMs),
            st: station.St,
            cn: request.Cn,
            password: station.Password,
            mn: station.Mn,
            cp: cp);
        var fragments = FragmentationCoordinator.Split(source, settings.MaxDataSegmentCharacters);
        interaction.PendingFragments.AddRange(fragments);
        foreach (var fragment in fragments)
            sessions.TrackDataQn(request.Qn.Value, fragment.Qn.Value);

        if (settings.DataUploadNeedAck)
        {
            interaction.PendingExeRtn = true;
            if (interaction.NextFragment() is { } first)
                messages.Add(new OutboundMessage(first, IsFragment: fragments.Count > 1));
        }
        else
        {
            while (interaction.NextFragment() is { } packet)
                messages.Add(new OutboundMessage(packet, IsFragment: fragments.Count > 1));
        }
        return $"生成 {CommandRegistry.Get(request.Cn.Value).Name}：{fragments.Count} 包，CP 长度 {cp.Length}";
    }

    private void WriteLog(Packet request, CommandSpec spec, string note) =>
        log.Write(new LogEntry(clock.Now, LogDirection.Info, request.Cn.Value, spec.Name, request.Qn.Value,
            string.Empty, note, true, null, null));

    private static Packet Build(int cn, string cp, Station station, int version, string qn) => new(
        flag: Flag.Create(version: version),
        qn: new Qn(qn),
        st: cn is >= 9000 and <= 9999 ? new StCode(StCode.Platform) : station.St,
        cn: new CnCode(cn),
        password: station.Password,
        mn: station.Mn,
        cp: cp);

    /// <summary>
    /// 渲染查询应答 CP 模板。{PolId} 优先取请求 CP，请求未带时使用 {PolId:默认值}；
    /// {Now14} 用当前时间。空模板或渲染结果为空时回退到标准示例，避免生成非法 CP。
    /// </summary>
    internal static string RenderResponseCp(string? template, string fallback, string? requestedPolId, DateTimeOffset now)
    {
        var source = string.IsNullOrWhiteSpace(template) ? fallback : template!;
        var rendered = RenderOnce(source, requestedPolId, now);
        return string.IsNullOrWhiteSpace(rendered) ? RenderOnce(fallback, requestedPolId, now) : rendered;
    }

    private static string RenderOnce(string template, string? requestedPolId, DateTimeOffset now)
    {
        var rendered = PolIdPlaceholder.Replace(template, match =>
        {
            if (!string.IsNullOrWhiteSpace(requestedPolId)) return requestedPolId!.Trim();
            var configured = match.Groups["default"].Value;
            return string.IsNullOrWhiteSpace(configured) ? FallbackPolId : configured.Trim();
        });
        return rendered.Replace("{Now14}", now.ToString("yyyyMMddHHmmss"), StringComparison.Ordinal);
    }

    internal static string? ExtractField(string cp, string name)
    {
        var marker = name + "=";
        var i = cp.IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return null;
        var start = i + marker.Length;
        var end = cp.IndexOfAny([';', ','], start);
        return end < 0 ? cp[start..] : cp[start..end];
    }

    private static bool HasField(string cp, string name) =>
        cp.Contains(name + "=", StringComparison.OrdinalIgnoreCase);

    private static string ReplaceField(string cp, string name, string value)
    {
        var marker = name + "=";
        var i = cp.IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return cp;
        var start = i + marker.Length;
        var end = cp.IndexOf(';', start);
        return end < 0 ? cp[..start] + value : cp[..start] + value + cp[end..];
    }
}
