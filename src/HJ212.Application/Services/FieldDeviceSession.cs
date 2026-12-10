using System.Text;
using HJ212.Application.Logging;
using HJ212.Application.Ports;
using HJ212.Domain.Commands;
using HJ212.Domain.Protocol;
using HJ212.Domain.Session;
using HJ212.Domain.Simulation;

namespace HJ212.Application.Services;

/// <summary>现场机会话：连接、接收分发、应答、心跳与定时上报的完整生命周期。</summary>
public sealed class FieldDeviceSession : IAsyncDisposable
{
    private readonly ITcpTransport _transport;
    private readonly IPacketCodec _codec;
    private readonly IClock _clock;
    private readonly ITraceLog _log;
    private readonly ISessionStore _sessions;
    private readonly SimulatorSettings _settings;
    private readonly CommandDispatcher _dispatcher;
    /// <summary>按 MN 隔离的运行时密钥表：密钥更新只影响下发帧所属的 MN。</summary>
    private readonly KeyRegistry _keys;
    private CancellationTokenSource? _lifetime;
    private CancellationTokenSource? _reportCts;
    private CancellationTokenSource? _heartbeatCts;
    private readonly List<Task> _backgroundTasks = [];
    private Task? _reportTask;
    private Task? _heartbeatTask;

    /// <summary>
    /// 定时上报报文工厂：由界面注入，使定时发送复用「报文参数构造」页的 CN/CP/Flag/ST/MN。
    /// null 时沿用内置 2011 实时数据生成（兼容无界面的测试/程序化调用）。
    /// 参数为递增序号，仅用于生成唯一 QN，保证并发交互可关联。
    /// </summary>
    public Func<int, Packet>? ReportPacketFactory { get; set; }

    /// <summary>
    /// 历史数据上传 CP 工厂（转发给分发器）：由界面注入，使上位机召测历史数据时
    /// 复用「报文参数构造」页 CP。null 时沿用内置因子清单生成（测试/程序化调用）。
    /// </summary>
    public Func<int, string>? DataUploadCpFactory
    {
        get => _dispatcher.DataUploadCpFactory;
        set => _dispatcher.DataUploadCpFactory = value;
    }

    /// <summary>定时上报已发送次数，供工厂生成唯一 QN。</summary>
    private int _reportSequence;

    public FieldDeviceSession(
        ITcpTransport transport,
        IPacketCodec codec,
        IClock clock,
        ITraceLog log,
        ISessionStore sessions,
        SimulatorSettings settings)
    {
        _transport = transport;
        _codec = codec;
        _clock = clock;
        _log = log;
        _sessions = sessions;
        _settings = settings;
        _dispatcher = new CommandDispatcher(clock, sessions, log);
        // 会话的密钥注册表以「用户配置的初始密钥」建槽，不取 settings.Key：
        // settings.Key 是运行时当前值，1014 更新后会被改写；若拿它建槽，重连后未更新密钥的 MN
        // 会被错误地套上新密钥，破坏按 MN 隔离。
        _keys = new KeyRegistry(settings.InitialKey);
        Station = new Station("默认现场机", settings.Mn, settings.Password, settings.St, [],
            keys: _keys.Material(settings.Mn));
    }

    public Station Station { get; set; }
    /// <summary>收到 1014 下发新密钥并切换编解码密钥后触发，参数为新密钥。</summary>
    public event EventHandler<string>? KeyUpdated;
    public ConnectionState State => _transport.State;
    public event EventHandler<ConnectionState>? StateChanged
    {
        add => _transport.StateChanged += value;
        remove => _transport.StateChanged -= value;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        var cfg = _settings.ToTransportConfig();
        AppLog.Info("Session", $"会话启动：模式={cfg.Mode}，目标={cfg.Host}:{cfg.Port}，MN={_settings.Mn}，ST={_settings.St}，握手={_settings.EnableHandshake}，心跳={_settings.AutoHeartbeat}({_settings.HeartbeatSeconds}s)，密钥长度={_settings.InitialKey?.Length ?? 0}");
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _lifetime.Token;
        // 握手必须等 TCP 真正连上再发；连接在后台完成，改为状态驱动。
        _transport.StateChanged += OnTransportStateChanged;
        _transport.StateChanged += OnTransportStateLog;
        await _transport.StartAsync(cfg, token);
        _backgroundTasks.Add(GuardAsync("接收分发", () => ReceiveLoopAsync(token)));
        _backgroundTasks.Add(GuardAsync("会话超时清理", () => CleanupLoopAsync(token)));
        // 心跳改为可运行时启停：由独立 CTS 控制，界面勾选/取消即时生效（原写法只在连接瞬间读一次开关）。
        if (_settings.AutoHeartbeat && CommandVersionCatalog.SupportsFieldDevice(_settings.ProtocolVersion, 9015))
            StartHeartbeatLoop(token);
        // 定时上报不再随连接/监听自动启动：必须由用户点「开始定时发送」手动开启（SetAutoReport）。
        AppLog.Info("Session", "会话启动完成，后台接收/清理任务已就绪");
    }

    private void OnTransportStateLog(object? sender, ConnectionState state) =>
        AppLog.Info("Session", $"连接状态切换 → {state}");

    private void OnTransportStateChanged(object? sender, ConnectionState state)
    {
        if (state != ConnectionState.Connected || !_settings.EnableHandshake ||
            !CommandVersionCatalog.SupportsFieldDevice(_settings.ProtocolVersion, 1001)) return;
        AppLog.Info("Session", "连接已建立，准备发送 1001 握手包");
        _ = Task.Run(async () =>
        {
            try { await SendHandshakeAsync(_lifetime?.Token ?? CancellationToken.None); }
            catch (Exception ex) { AppLog.Error("Session", "握手任务异常", ex); }
        });
    }

    public async Task StopAsync()
    {
        AppLog.Info("Session", "会话停止开始");
        _transport.StateChanged -= OnTransportStateChanged;
        _transport.StateChanged -= OnTransportStateLog;
        _lifetime?.Cancel();
        // 先摘除当前循环引用并取消：字段置空后后台的 ContinueWith 不会误判为「自然结束」。
        CancellationTokenSource? reportCts;
        CancellationTokenSource? heartbeatCts;
        Task? reportTask;
        Task? heartbeatTask;
        Task[] retiring;
        lock (_loopGate)
        {
            reportCts = _reportCts; _reportCts = null;
            heartbeatCts = _heartbeatCts; _heartbeatCts = null;
            reportTask = _reportTask; _reportTask = null;
            heartbeatTask = _heartbeatTask; _heartbeatTask = null;
            retiring = _retiringLoops.ToArray();
        }
        foreach (var cts in new[] { reportCts, heartbeatCts })
        {
            if (cts is null) continue;
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
        // 统一 await 全部后台任务：断线期间它们不应 faulted 退出，即使异常也在此吞掉，
        // 避免 StopAsync 抛出未观察异常（B2）。循环任务的 CTS 由其自身收尾流程释放。
        var all = _backgroundTasks.Concat(retiring)
            .Concat(reportTask is null ? [] : [reportTask])
            .Concat(heartbeatTask is null ? [] : [heartbeatTask])
            .ToArray();
        await Task.WhenAll(all);
        _backgroundTasks.Clear();
        lock (_loopGate) _retiringLoops.Clear();
        await _transport.DisposeAsync();
        reportCts?.Dispose();
        heartbeatCts?.Dispose();
        _lifetime?.Dispose();
        _lifetime = null;
        AppLog.Info("Session", "会话停止完成");
    }

    /// <summary>定时上报因达到推送次数上限自然结束时触发（非用户手动停止、非断线取消）。</summary>
    public event EventHandler? AutoReportCompleted;

    /// <summary>是否正在定时上报（供界面同步按钮与状态）。</summary>
    public bool IsAutoReportRunning => _reportTask is not null;

    /// <summary>不重连启停定时上报，供界面“开始/停止定时发送”使用。</summary>
    // 循环的启停可能来自 UI 线程与后台线程；字段摘除、CTS 释放必须同步，
    // 否则会出现「Cancel 后立即 Dispose，而后台任务仍在 await cts.Token」的竞态。
    private readonly object _loopGate = new();
    private readonly List<Task> _retiringLoops = [];

    public void SetAutoReport(bool enabled)
    {
        if (_lifetime is null) return;
        AppLog.Info("Session", $"定时发送切换：{(enabled ? "启动" : "停止")}");
        if (enabled && _reportTask is null)
            StartReportLoop(_lifetime.Token);
        else if (!enabled && _reportTask is not null)
            StopLoop(ref _reportCts, ref _reportTask, "定时上报");
    }

    /// <summary>不重连启停心跳，供界面「自动心跳-启用」勾选即时生效。</summary>
    public void SetHeartbeat(bool enabled)
    {
        if (_lifetime is null) return;
        var effective = enabled && CommandVersionCatalog.SupportsFieldDevice(_settings.ProtocolVersion, 9015);
        AppLog.Info("Session", $"自动心跳切换：请求={(enabled ? "启用" : "关闭")}，实际={(effective ? "启用" : "关闭")}，版本={Flag.Versions.NameOf(_settings.ProtocolVersion)}");
        // settings 是开关的唯一真相源：2005/2017 没有 9015，不能仅隐藏 UI 而后台继续发送。
        _settings.AutoHeartbeat = effective;
        if (effective && _heartbeatTask is null)
            StartHeartbeatLoop(_lifetime.Token);
        else if (!effective && _heartbeatTask is not null)
            StopLoop(ref _heartbeatCts, ref _heartbeatTask, "心跳");
    }

    /// <summary>
    /// 停止循环：先摘除字段（让界面可立即重新启动），再发取消信号；
    /// CTS 必须等后台任务真正退出后才释放，否则仍在 await token 的任务会踩到已释放对象。
    /// 收尾任务登记在 _retiringLoops，StopAsync 会一并等待，保证关闭干净。
    /// </summary>
    private void StopLoop(ref CancellationTokenSource? ctsField, ref Task? taskField, string name)
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_loopGate)
        {
            cts = ctsField;
            task = taskField;
            ctsField = null;
            taskField = null;
        }
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { /* 已收尾，幂等 */ }

        if (task is null) { cts.Dispose(); return; }

        var retire = Task.Run(async () =>
        {
            try { await task.ConfigureAwait(false); }
            catch (Exception ex) { AppLog.Warn("Session", $"后台循环「{name}」收尾异常", ex); }
            finally { cts.Dispose(); }
        });
        lock (_loopGate)
        {
            _retiringLoops.RemoveAll(t => t.IsCompleted);
            _retiringLoops.Add(retire);
        }
    }

    private void StartHeartbeatLoop(CancellationToken parent)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(parent);
        _heartbeatCts = cts;
        _heartbeatTask = GuardAsync("心跳", () => HeartbeatLoopAsync(cts.Token));
    }

    private void StartReportLoop(CancellationToken parent)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(parent);
        _reportCts = cts;
        var task = GuardAsync("定时上报", () => ReportLoopAsync(cts.Token));
        _reportTask = task;
        // 循环自然结束（次数到上限）时把状态复位并通知界面；取消/断线场景不触发。
        _ = task.ContinueWith(_ =>
        {
            if (cts.IsCancellationRequested) return; // 手动停止/断线由 StopLoop 收尾
            lock (_loopGate)
            {
                if (ReferenceEquals(_reportTask, task)) _reportTask = null;
                if (ReferenceEquals(_reportCts, cts)) _reportCts = null;
            }
            cts.Dispose(); // 自然结束时也要释放，避免 CTS 泄漏
            AutoReportCompleted?.Invoke(this, EventArgs.Empty);
        }, TaskContinuationOptions.ExecuteSynchronously);
    }

    /// <summary>包装后台循环：任何非取消异常都记录后结束该循环，不影响其它任务，也不产生未观察异常。</summary>
    private async Task GuardAsync(string name, Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Error("Session", $"后台任务「{name}」异常退出", ex);
            _log.Write(new LogEntry(_clock.Now, LogDirection.Error, 0, name, string.Empty,
                string.Empty, ex.Message, false, null, null));
        }
    }

    public async Task SendManualAsync(Packet packet, CancellationToken ct = default)
    {
        if (!CommandVersionCatalog.SupportsFieldDevice(_settings.ProtocolVersion, packet.Cn.Value))
            throw new InvalidOperationException(
                $"{Flag.Versions.NameOf(_settings.ProtocolVersion)} 不支持现场机发送 CN={packet.Cn.Value}，请切换协议版本或选择该版本命令");
        RegisterOutboundInteraction(packet);
        await SendPacketAsync(packet, null, ct);
    }

    /// <summary>
    /// 现场机主动发出的报文也要登记交互：通知类等 9013，数据上传按 Flag.D 等 9014。
    /// 这样上位机按标准用“报文自身 QN”应答时能正确关联。
    /// </summary>
    private void RegisterOutboundInteraction(Packet packet)
    {
        var spec = CommandRegistry.Find(packet.Cn.Value);
        if (spec is null) return;

        CommandFlow? flow = packet.Cn.Value switch
        {
            // 现场机主动发出的报文要按“现场机上行变体”判定流程（同 CN 有上下行两种时，
            // FirstFor 会取到上位机请求变体，导致数据上传报文不登记 9014 交互）。
            1014 => packet.Cp.Contains("NewSK=", StringComparison.OrdinalIgnoreCase)
                ? CommandFlow.RequestOnly : CommandFlow.NotifyOnly,
            9015 => CommandFlow.NotifyOnly, // 心跳 NeedReply=true，上位机回 9013
            _ => CommandCpCatalog.FirstFieldDeviceFor(packet.Cn.Value, _settings.ProtocolVersion)?.Flow
        };
        flow ??= spec.Reply == ReplyPolicy.Notify9013 ? CommandFlow.NotifyOnly : CommandFlow.RequestOnly;

        if (flow == CommandFlow.NotifyOnly)
        {
            var interaction = new Interaction(packet.Qn.Value, packet.Cn.Value, needDataAck: false);
            // 通知类也可能等 9013（心跳/1014 获取密钥），登记已发数据包使应答可关联。
            if (packet.Flag.NeedReply) interaction.TrackSentPacket(packet.Qn.Value);
            _sessions.Save(interaction);
        }
        else if (flow == CommandFlow.DataUpload && packet.Flag.NeedReply)
        {
            var interaction = new Interaction(packet.Qn.Value, packet.Cn.Value, needDataAck: true);
            interaction.TrackSentPacket(packet.Qn.Value);
            _sessions.Save(interaction);
        }
    }

    /// <summary>发送手工编辑的原始线路帧（用于"允许手动编辑报文"调试场景）。</summary>
    public Task SendRawFrameAsync(string frameText, CancellationToken ct = default)
    {
        var frame = Encoding.ASCII.GetBytes(frameText.TrimEnd('\r', '\n'));
        return SendRawFrameAsync(frame, ct);
    }

    /// <summary>发送标准线路帧的原始字节（密文数据区为 {0x..} Hex 文本，纯 ASCII）。</summary>
    public async Task SendRawFrameAsync(byte[] frame, CancellationToken ct = default)
    {
        var text = Encoding.ASCII.GetString(frame);
        var cn = TryReadCn(text, out var code) ? code : 0;
        _log.Write(new LogEntry(_clock.Now, LogDirection.Sent, cn,
            "手工原始帧", string.Empty, FormatRaw(frame), text, true, null, null));
        await SafeTransportSendAsync(frame, ct);
    }

    private static bool TryReadMn(string text, out string? mn)
    {
        mn = null;
        var i = text.IndexOf(";MN=", StringComparison.Ordinal);
        if (i < 0) return false;
        var start = i + 4;
        var end = text.IndexOf(';', start);
        var token = end < 0 ? text[start..] : text[start..end];
        mn = token.Trim();
        return mn.Length > 0;
    }

    private static bool TryReadCn(string text, out int code)
    {
        code = 0;
        var i = text.IndexOf(";CN=", StringComparison.Ordinal);
        if (i < 0) return false;
        var start = i + 4;
        var end = text.IndexOf(';', start);
        var token = end < 0 ? text[start..] : text[start..end];
        return int.TryParse(token, out code);
    }

    /// <summary>提供某 MN 当前使用的密钥（供 UI 预览/解析按 MN 取密钥）。</summary>
    public string KeyFor(string? mn) => _keys.Get(mn);

    /// <summary>
    /// 用户在界面显式修改配置密钥 / 切换 SM4 时调用：重配所有 MN 的密钥槽。
    /// 与 1014 的单 MN 更新区分开——用户改配置是全局意图，旧的临时密钥全部作废。
    /// </summary>
    public void ConfigureKey(string configuredKey)
    {
        _settings.InitialKey = configuredKey;
        _settings.Key = configuredKey;
        _keys.Configure(configuredKey);
        RefreshStation();
    }

    public void RefreshStation()
    {
        Station = new Station(Station.Name, _settings.Mn, _settings.Password, _settings.St, Station.Factors,
            Station.Sampling, _keys.Material(_settings.Mn));
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        await foreach (var frame in _transport.ReceiveAsync(ct))
        {
            Packet packet;
            try
            {
                // 按帧自身 MN 取密钥：不同现场机的密钥更新互不干扰。
                var text = Encoding.ASCII.GetString(frame.Span);
                var frameMn = TryReadMn(text, out var parsedMn) ? parsedMn : Station.Mn.Value;
                packet = _codec.Decode(frame, _keys.Get(frameMn));
            }
            catch (Exception ex)
            {
                var text = Encoding.ASCII.GetString(frame.Span);
                var cn = TryReadCn(text, out var parsedCn) ? parsedCn : 0;
                AppLog.Warn("Session", $"报文解析失败（CN={cn}，{frame.Length} 字节）：{ex.Message}", ex);
                _log.Write(new LogEntry(_clock.Now, LogDirection.Error, cn, "解析失败", string.Empty,
                    FormatRaw(frame.Span), ex.Message, false, null, null,
                    BuildDecodeDiagnostic(frame, ex, cn)));
                continue;
            }

            var spec = CommandRegistry.Find(packet.Cn.Value);
            // 解码器已校验 CRC（必要时先解密），此处不再对线路字节重复计算。
            _log.Write(new LogEntry(_clock.Now, LogDirection.Received, packet.Cn.Value,
                spec?.Name ?? "未知命令", packet.Qn.Value, FormatRaw(frame.Span),
                packet.BuildPlainDataSegment(), true,
                packet.Fragment?.ToString(), null));

            var keyBefore = _settings.Key;
            var result = _dispatcher.Dispatch(packet, Station, _settings);
            if (!string.Equals(keyBefore, _settings.Key, StringComparison.Ordinal))
            {
                // 1014 下发：只更新该帧 MN 自己的密钥槽，其它 MN 保持原密钥；
                // 时间用该帧的 SKCreateTime，不拿 Station（另一个 MN）的密钥材料时间张冠李戴。
                var createdAt = _dispatcher.LastKeyCreatedAt ?? Station.Keys.CreatedAt;
                _keys.Update(packet.Mn.Value, _settings.Key, createdAt);
                AppLog.Info("Session", $"收到 1014 新密钥：MN={packet.Mn.Value}，长度={_settings.Key.Length}");
                KeyUpdated?.Invoke(this, _settings.Key);
            }
            foreach (var message in result.Messages)
            {
                if (message.Suppress) continue;
                if (_settings.SuppressAck && message.Packet.Cn.Value is >= 9011 and <= 9014) continue;
                if (message.Delay > TimeSpan.Zero)
                    await Task.Delay(message.Delay, ct);
                await SendPacketAsync(message.Packet, message.Faults, ct);
            }
        }
    }

    /// <summary>编码并发送一个数据包；断线时记录并返回 false，不抛异常、不终止后台循环。</summary>
    private async Task<bool> SendPacketAsync(Packet packet, FaultInjectionOptions? faults, CancellationToken ct)
    {
        // 故障配置的唯一真相源：命令级显式 faults 优先，否则取 UI 实时写入的 settings。
        var effective = faults ?? _settings.ToFaultOptions();
        // 在发送侧做唯一一次概率抽样，再把结果固化进 options（概率置 100 或改 None）：
        // 下游 Encode/Apply 不再随机，日志的「注入」标注与线路帧实际扰动严格一一对应。
        // 旧实现只看 faults 参数（恒为 null），导致注入从来不会被日志标注、CRC 也恒记通过。
        var injected = FaultInjector.ShouldInject(effective);
        var applied = injected
            ? effective with { ProbabilityPercent = 100 }
            : new FaultInjectionOptions(FaultKind.None);

        // 按目标 MN 取密钥，确保应答/心跳用对应现场机自己的密钥加密。
        var frame = _codec.Encode(packet, _keys.Get(packet.Mn.Value), applied);
        var injection = injected ? effective.Kind.ToString() : null;
        // 只有 CRC 错误故障会让线路帧 CRC 失配；长度/字段故障均保持 CRC 有效（便于针对性容错测试）。
        var crcOk = !(injected && effective.Kind == FaultKind.CrcError);
        _log.Write(new LogEntry(_clock.Now, LogDirection.Sent, packet.Cn.Value,
            CommandRegistry.Find(packet.Cn.Value)?.Name ?? "未知命令", packet.Qn.Value,
            FormatRaw(frame), packet.BuildPlainDataSegment(),
            crcOk, packet.Fragment?.ToString(), injection));
        return await SafeTransportSendAsync(frame, ct);
    }

    /// <summary>实际写 Socket；断线/对端关闭时记录为“发送失败（连接不可用）”并返回 false。</summary>
    private async Task<bool> SafeTransportSendAsync(byte[] frame, CancellationToken ct)
    {
        try
        {
            await _transport.SendAsync(frame, ct);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            AppLog.Warn("Session", $"发送失败（连接不可用，{frame.Length} 字节已丢弃）：{ex.GetType().Name}: {ex.Message}", ex);
            _log.Write(new LogEntry(_clock.Now, LogDirection.Error, 0, "发送失败", string.Empty,
                string.Empty, $"连接不可用，报文已丢弃：{ex.Message}", false, null, null));
            return false;
        }
    }

    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _settings.HeartbeatSeconds)));
        while (await timer.WaitForNextTickAsync(ct))
        {
            // 防御性复核：settings 是开关唯一真相源。即使某条路径漏调 SetHeartbeat(false)，
            // 只要开关是关的就绝不发心跳；循环保持存活，重新勾选后下一周期立即恢复。
            if (!_settings.AutoHeartbeat) continue;
            // 运行中切换到 2005/2017 后立即停发；9015 只在 2025 表 12 中定义。
            if (!CommandVersionCatalog.SupportsFieldDevice(_settings.ProtocolVersion, 9015)) continue;
            // 断线期间跳过本轮心跳，等重连后下一周期再发；不因发送失败终止循环。
            if (_transport.State != ConnectionState.Connected && _transport.State != ConnectionState.Listening)
                continue;
            // 心跳为标准现场机上行命令（C.54）：ST 用现场机系统编码、Flag.D=1 等 9013。
            var packet = new Packet(Flag.Create(version: _settings.ProtocolVersion, needReply: true), NewQn(),
                Station.St, new CnCode(9015), Station.Password, Station.Mn, string.Empty);
            RegisterOutboundInteraction(packet);
            await SendPacketAsync(packet, null, ct);
        }
    }

    private async Task ReportLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _settings.ReportIntervalSeconds)));
        var limit = Math.Max(0, _settings.ReportCount); // 0 = 持续推送
        var sent = 0;
        while (await timer.WaitForNextTickAsync(ct))
        {
            if (ct.IsCancellationRequested) break;
            if (_transport.State != ConnectionState.Connected && _transport.State != ConnectionState.Listening)
                continue; // 断线期间不生成待发交互，避免会话滞留

            var now = _clock.Now;
            // 统一数据源：优先用界面「报文参数构造」注入的工厂，让定时发送的数据可在界面调整；
            // 未注入时沿用内置 2011 实时数据生成（测试/程序化调用的默认行为）。
            var packet = ReportPacketFactory is not null
                ? ReportPacketFactory(++_reportSequence)
                : new Packet(Flag.Create(version: _settings.ProtocolVersion, needReply: _settings.DataUploadNeedAck),
                    NewQn(), Station.St, new CnCode(2011), Station.Password, Station.Mn,
                    ValueGenerator.BuildCp(Station, now));
            // 应答策略跟随报文自身 Flag.D，与手工发送使用同一语义；命令流程仍按 CN 判定。
            var needAck = packet.Flag.NeedReply;
            var cn = packet.Cn.Value;

            // 主动上报走“已发即跟踪”路径：登记已发数据包，使 9014 用数据 QN 也能关联；
            // 状态进入 DataUploading，SentFragments=1，9014 到达后正确 Complete（修复 B1）。
            // CN 与 Flag.D 都取自实际报文（可能来自界面工厂），不再写死 2011/DataUploadNeedAck。
            var interaction = new Interaction(packet.Qn.Value, cn, needDataAck: needAck);
            interaction.TrackSentPacket(packet.Qn.Value);
            _sessions.Save(interaction);

            if (!needAck)
            {
                // C.55：不应答时发送一次即完成（重发仅对需应答报文有意义）。
                var ok = await SendPacketAsync(packet, null, ct);
                interaction.Complete();
                _sessions.Remove(packet.Qn.Value);
                if (ok) sent++;
            }
            else
            {
                var delivered = false;
                for (var attempt = 0; attempt <= _settings.AckRetryCount && !ct.IsCancellationRequested; attempt++)
                {
                    var sentOk = await SendPacketAsync(packet, null, ct);
                    if (!sentOk) break; // 断线，本轮放弃，交由重连后下一周期处理
                    delivered = true;
                    var deadline = DateTimeOffset.UtcNow.AddMilliseconds(_settings.AckTimeoutMs);
                    while (!ct.IsCancellationRequested && DateTimeOffset.UtcNow < deadline
                           && interaction.State != InteractionState.Completed
                           && interaction.State != InteractionState.TimedOut)
                        await Task.Delay(100, ct);
                    if (interaction.State == InteractionState.Completed) break;
                    interaction.Retry();
                    // 超时清理循环会把过期交互从会话库移除；重试把它从 TimedOut 复活后必须重新登记，
                    // 否则补发的报文回来的 9014 找不到关联交互（"无匹配交互"）。
                    _sessions.Save(interaction);
                }
                _sessions.Remove(packet.Qn.Value);
                // 断线时一包都没发出不应计入推送次数上限，否则真实未送达却提前结束本轮。
                if (delivered) sent++;
            }

            if (limit > 0 && sent >= limit) break; // 达到推送次数上限，自然结束
        }
    }

    /// <summary>定期扫描在册交互，超时未收到 9013/9014 的清理掉，避免永久滞留。</summary>
    private async Task CleanupLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var timeout = TimeSpan.FromMilliseconds(Math.Max(1000, _settings.AckTimeoutMs));
        while (await timer.WaitForNextTickAsync(ct))
        {
            var expired = _sessions.PurgeExpired(timeout);
            foreach (var qn in expired)
            {
                AppLog.Warn("Session", $"交互超时已清理：QN={qn}，超时阈值={timeout.TotalMilliseconds:0}ms");
                _log.Write(new LogEntry(_clock.Now, LogDirection.Error, 0, "交互超时", string.Empty, qn,
                    "等待 9013/9014 超时，交互已清理", false, null, null));
            }
        }
    }

    private async Task SendHandshakeAsync(CancellationToken ct)
    {
        // 状态回调与后台任务之间存在调度窗口，发送前再次按版本复核，避免切到旧版后仍发出 1001。
        var version = _settings.ProtocolVersion;
        if (!CommandVersionCatalog.SupportsFieldDevice(version, 1001)) return;
        var cp = CommandCpCatalog.FirstFieldDeviceFor(1001, version)?.RenderCp(_clock.Now) ?? string.Empty;
        // 握手 1001 为标准现场机上行命令（C.2）：ST 用现场机系统编码、Flag.D=1 等 9013。
        var packet = new Packet(Flag.Create(version: version, needReply: true), NewQn(),
            Station.St, new CnCode(1001), Station.Password, Station.Mn, cp);
        RegisterOutboundInteraction(packet);
        AppLog.Debug("Session", $"发送 1001 握手包：QN={packet.Qn.Value}");
        await SendPacketAsync(packet, null, ct);
    }

    private Qn NewQn() => Qn.Unique(_clock.Now);

    /// <summary>
    /// 把解码失败整理成可诊断文本：失败阶段、帧长/声明长度、CRC 声明值与重算值、以及可能原因。
    /// 各段以换行分隔，便于在日志卡片与导出文本中逐行阅读。
    /// </summary>
    private static string BuildDecodeDiagnostic(ReadOnlyMemory<byte> frame, Exception ex, int cn)
    {
        var bytes = frame.Span;
        var lines = new List<string>();

        var stage = ex switch
        {
            CrcMismatchException => "CRC 校验",
            FormatException fe => fe.Message switch
            {
                var m when m.Contains("##", StringComparison.Ordinal) => "包头校验",
                var m when m.Contains("长度", StringComparison.Ordinal) => "长度校验",
                var m when m.Contains("包尾", StringComparison.Ordinal) || m.Contains("\\r\\n", StringComparison.Ordinal) => "包尾校验",
                var m when m.Contains("解密") || m.Contains("密文") || m.Contains("Hex", StringComparison.Ordinal) => "数据区解密",
                _ => "字段解析"
            },
            _ => "报文解码"
        };
        lines.Add("失败阶段：" + stage);

        if (bytes.Length >= 6)
        {
            var declared = Encoding.ASCII.GetString(bytes.Slice(2, 4));
            var declaredOk = int.TryParse(declared, out var n) && bytes.Length >= 12;
            lines.Add($"帧长：{bytes.Length} 字节；长度字段：{declared}" +
                      (declaredOk ? $"；数据段：{bytes.Length - 12} 字符" : string.Empty));
        }
        if (cn > 0)
            lines.Add($"报文命令：CN={cn}（{CommandRegistry.Find(cn)?.Name ?? "未注册"}）");

        if (ex is CrcMismatchException crc)
        {
            lines.Add($"CRC 声明值：{crc.Expected}；本地重算：{crc.Actual}");
            lines.Add("原因：帧内 CRC 与按 HJ 212—2025 附录 A.1 算法重算结果不符（初值 FFFF、多项式 A001、每字节先执行 crc=(crc>>8)^byte、结果高字节在前）。");
            lines.Add("常见成因：对端 CRC 算法/初值/字节序不同；数据段被改动后未重算 CRC；传输中被截断或篡改；密钥与版本不匹配导致解密错误。");
        }
        else
        {
            lines.Add("异常信息：" + ex.Message);
            lines.Add("常见成因：帧未以 ##+4 位长度开头、未以 CRLF 结束，或数据段字段/密文格式不符合标准。");
        }
        return string.Join("\n", lines);
    }

    private static string FormatRaw(ReadOnlySpan<byte> bytes)
    {
        var sb = new StringBuilder();
        foreach (var b in bytes)
            sb.Append(b is >= 0x20 and < 0x7F ? ((char)b).ToString() : "{" + b.ToString("X2") + "}");
        return sb.ToString();
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
