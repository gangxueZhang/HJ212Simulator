using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using FluentAssertions;
using HJ212.Application.Ports;
using HJ212.Application.Services;
using HJ212.Domain.Protocol;
using HJ212.Infrastructure.Codec;
using Xunit;

namespace HJ212.Infrastructure.Tests;

/// <summary>可控脚本化传输：注入上行帧、记录所有下行帧，不依赖真实端口。</summary>
internal sealed class ScriptedTransport : ITcpTransport
{
    private readonly Channel<ReadOnlyMemory<byte>> _inbound = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
    private readonly object _gate = new();
    private readonly List<byte[]> _sent = [];

    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;
    public event EventHandler<ConnectionState>? StateChanged;

    public Task StartAsync(TransportConfig config, CancellationToken ct)
    {
        State = ConnectionState.Connected;
        StateChanged?.Invoke(this, ConnectionState.Connected);
        return Task.CompletedTask;
    }

    public Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        lock (_gate) _sent.Add(frame.ToArray());
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReceiveAsync(
        [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var item in _inbound.Reader.ReadAllAsync(ct))
            yield return item;
    }

    public void Push(byte[] frame) => _inbound.Writer.TryWrite(frame);
    public IReadOnlyList<byte[]> Snapshot() { lock (_gate) return _sent.ToList(); }
    public ValueTask DisposeAsync() { _inbound.Writer.TryComplete(); return ValueTask.CompletedTask; }
}

internal sealed class RecordingLog : ITraceLog
{
    private readonly object _gate = new();
    private readonly List<LogEntry> _entries = [];
    public event EventHandler<LogEntry>? EntryAdded;

    public void Write(LogEntry entry)
    {
        lock (_gate) _entries.Add(entry);
        EntryAdded?.Invoke(this, entry);
    }

    public IReadOnlyList<LogEntry> Recent(int count = 500)
    {
        lock (_gate) return _entries.TakeLast(count).ToList();
    }

    public IReadOnlyList<LogEntry> Snapshot() { lock (_gate) return _entries.ToList(); }
}

internal sealed class FixedClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset Now { get; } = now;
}

/// <summary>
/// 故障注入的「会话级」验证：UI 设置 → SimulatorSettings → FieldDeviceSession → PacketCodec → 线路帧，
/// 以及收发日志是否如实标注注入事件。用真实 PacketCodec + 真实 FieldDeviceSession，只替换传输层。
/// </summary>
public class FaultInjectionSessionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    private static SimulatorSettings Settings()
    {
        var s = new SimulatorSettings
        {
            Mode = TransportMode.Client,
            AutoHeartbeat = false,
            AutoReport = false,
            EnableHandshake = false,
            AutoReconnect = false,
            DataUploadNeedAck = false,
            Key = string.Empty, // 明文帧，便于逐字节核对
            St = StCode.Water
        };
        return s;
    }

    private static Packet Outbound(int cn = 2011) => new(
        Flag.Create(needReply: true), new Qn("20261203100000001"), new StCode(StCode.Water),
        new CnCode(cn), new Password("123456"), new MnCode(MnCode.Sample),
        "DataTime=20261203100000;w01018-Rtd=1.00");

    private static Packet Request(int cn, string cp = "") => new(
        Flag.Create(needReply: true), new Qn("20261203100000001"), new StCode(StCode.Platform),
        new CnCode(cn), new Password("123456"), new MnCode(MnCode.Sample), cp);

    private static FieldDeviceSession Session(
        ScriptedTransport transport, RecordingLog log, SimulatorSettings settings) =>
        new(transport, new PacketCodec(), new FixedClock(Now), log, new SessionStore(), settings);

    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(20);
        }
        condition().Should().BeTrue("等待条件超时");
    }

    [Theory]
    [InlineData(FaultKind.CrcError)]
    [InlineData(FaultKind.LengthTooLarge)]
    [InlineData(FaultKind.LengthTooSmall)]
    [InlineData(FaultKind.FieldError)]
    [InlineData(FaultKind.TruncatedFrame)]
    [InlineData(FaultKind.DuplicateFrame)]
    public async Task 报文级故障应真正改变线路帧并在日志标注注入(FaultKind kind)
    {
        var transport = new ScriptedTransport();
        var log = new RecordingLog();
        var settings = Settings();
        settings.FaultKind = kind;
        settings.FaultProbabilityPercent = 100;

        await using var session = Session(transport, log, settings);
        await session.SendManualAsync(Outbound());

        var sent = transport.Snapshot();
        sent.Should().ContainSingle();
        var text = Encoding.ASCII.GetString(sent[0]);
        var clean = Encoding.ASCII.GetString(Outbound().Serialize());
        text.Should().NotBe(clean, $"{kind} 应改变实际发出的字节");

        // 界面提示「注入事件在收发日志的注入列标注」：日志必须如实记录本次注入。
        var entry = log.Snapshot().Should().ContainSingle(e => e.Direction == LogDirection.Sent).Subject;
        entry.Injection.Should().Be(kind.ToString(), "收发日志应标注本次注入的故障类型");
    }

    [Fact]
    public async Task CRC错误注入应让日志标记校验失败()
    {
        var transport = new ScriptedTransport();
        var log = new RecordingLog();
        var settings = Settings();
        settings.FaultKind = FaultKind.CrcError;
        settings.FaultProbabilityPercent = 100;

        await using var session = Session(transport, log, settings);
        await session.SendManualAsync(Outbound());

        var entry = log.Snapshot().Single(e => e.Direction == LogDirection.Sent);
        entry.CrcOk.Should().BeFalse("注入 CRC 错误后日志不应仍显示校验通过");
        var act = () => Packet.Decode(transport.Snapshot()[0]);
        act.Should().Throw<CrcMismatchException>("对端应确实解出坏帧");
    }

    [Fact]
    public async Task 概率为零时不应注入也不应标注()
    {
        var transport = new ScriptedTransport();
        var log = new RecordingLog();
        var settings = Settings();
        settings.FaultKind = FaultKind.CrcError;
        settings.FaultProbabilityPercent = 0;

        await using var session = Session(transport, log, settings);
        await session.SendManualAsync(Outbound());

        Encoding.ASCII.GetString(transport.Snapshot()[0])
            .Should().Be(Encoding.ASCII.GetString(Outbound().Serialize()));
        var entry = log.Snapshot().Single(e => e.Direction == LogDirection.Sent);
        entry.Injection.Should().BeNull();
        entry.CrcOk.Should().BeTrue();
    }

    [Fact]
    public async Task 无故障时不应有任何注入标注()
    {
        var transport = new ScriptedTransport();
        var log = new RecordingLog();

        await using var session = Session(transport, log, Settings());
        await session.SendManualAsync(Outbound());

        var entry = log.Snapshot().Single(e => e.Direction == LogDirection.Sent);
        entry.Injection.Should().BeNull();
        entry.CrcOk.Should().BeTrue();
    }

    [Fact]
    public async Task 故意不应答应阻止9011与9012()
    {
        var transport = new ScriptedTransport();
        var log = new RecordingLog();
        var settings = Settings();
        settings.SuppressAck = true;

        await using var session = Session(transport, log, settings);
        await session.StartAsync();
        transport.Push(Request(2011).Serialize());

        await WaitForAsync(() => log.Snapshot().Any(e =>
            e.Direction == LogDirection.Received && e.Cn == 2011));
        await Task.Delay(150);
        transport.Snapshot().Should().BeEmpty("勾选故意不应答后不应发出 9011/9012");
    }

    [Fact]
    public async Task 未勾选不应答时应正常返回9011与9012()
    {
        var transport = new ScriptedTransport();
        var log = new RecordingLog();

        await using var session = Session(transport, log, Settings());
        await session.StartAsync();
        transport.Push(Request(2011).Serialize());

        await WaitForAsync(() => transport.Snapshot().Count >= 2);
        transport.Snapshot().Select(f => Packet.Decode(f).Cn.Value).Should().Equal(9011, 9012);
    }

    [Fact]
    public async Task 丢弃数据报文应只回9011与9012而不上传2061数据()
    {
        var transport = new ScriptedTransport();
        var log = new RecordingLog();
        var settings = Settings();
        settings.DropData = true;

        await using var session = Session(transport, log, settings);
        await session.StartAsync();
        transport.Push(Request(2061, "BeginTime=20261203090000;EndTime=20261203100000").Serialize());

        await WaitForAsync(() => log.Snapshot().Any(e =>
            e.Direction == LogDirection.Received && e.Cn == 2061));
        await Task.Delay(150);
        var cns = transport.Snapshot().Select(f => Packet.Decode(f).Cn.Value).ToList();
        // 丢弃数据报文后只应剩 9011/9012，不应再有 2061 数据帧
        cns.Should().Equal(9011, 9012);
    }

    [Fact]
    public async Task 未勾选丢弃数据时应按序返回9011数据9012()
    {
        var transport = new ScriptedTransport();
        var log = new RecordingLog();

        await using var session = Session(transport, log, Settings());
        await session.StartAsync();
        transport.Push(Request(2061, "BeginTime=20261203090000;EndTime=20261203100000").Serialize());

        await WaitForAsync(() => transport.Snapshot().Count >= 3);
        transport.Snapshot().Select(f => Packet.Decode(f).Cn.Value).Should().Equal(9011, 2061, 9012);
    }
}
