using FluentAssertions;
using HJ212.Application.Services;
using HJ212.Domain.Protocol;
using HJ212.Infrastructure.Codec;
using Xunit;

namespace HJ212.Infrastructure.Tests;

public class VersionCommandSessionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private static SimulatorSettings Settings(int version) => new()
    {
        Mode = Application.Ports.TransportMode.Client,
        ProtocolVersion = version,
        AutoHeartbeat = false,
        AutoReport = false,
        EnableHandshake = false,
        AutoReconnect = false,
        DataUploadNeedAck = false,
        Key = string.Empty,
        St = StCode.Water
    };

    private static Packet Outbound(int cn) => new(
        Flag.Create(needReply: true), new Qn("20261204120000001"), new StCode(StCode.Water),
        new CnCode(cn), new Password("123456"), new MnCode(MnCode.Sample), string.Empty);

    private static FieldDeviceSession Session(
        ScriptedTransport transport, RecordingLog log, SimulatorSettings settings) =>
        new(transport, new PacketCodec(), new FixedClock(Now), log, new SessionStore(), settings);

    [Theory]
    [InlineData(Flag.Version2005)]
    [InlineData(Flag.Version2017)]
    public async Task 旧版手工发送9015应在线路发送前拒绝(int version)
    {
        var transport = new ScriptedTransport();
        await using var session = Session(transport, new RecordingLog(), Settings(version));

        var act = () => session.SendManualAsync(Outbound(9015));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*9015*");
        transport.Snapshot().Should().BeEmpty();
    }

    [Fact]
    public async Task 旧版即使打开心跳和1001握手也不应发送2025独命令()
    {
        var transport = new ScriptedTransport();
        var settings = Settings(Flag.Version2017);
        settings.AutoHeartbeat = true;
        settings.EnableHandshake = true;
        settings.HeartbeatSeconds = 1;
        await using var session = Session(transport, new RecordingLog(), settings);

        await session.StartAsync();
        await Task.Delay(1200);

        transport.Snapshot().Should().BeEmpty();
        await session.StopAsync();
    }

    [Fact]
    public async Task 运行中切到2017后心跳循环应立即停用9015()
    {
        var transport = new ScriptedTransport();
        var settings = Settings(Flag.Version2025);
        settings.AutoHeartbeat = true;
        settings.HeartbeatSeconds = 1;
        await using var session = Session(transport, new RecordingLog(), settings);

        await session.StartAsync();
        settings.ProtocolVersion = Flag.Version2017;
        session.SetHeartbeat(true); // 模拟界面切换版本后的同步调用
        await Task.Delay(1200);

        settings.AutoHeartbeat.Should().BeFalse();
        transport.Snapshot().Should().BeEmpty();
        await session.StopAsync();
    }

    [Fact]
    public async Task 版本2025心跳仍应正常发送9015()
    {
        var transport = new ScriptedTransport();
        var settings = Settings(Flag.Version2025);
        settings.AutoHeartbeat = true;
        settings.HeartbeatSeconds = 1;
        await using var session = Session(transport, new RecordingLog(), settings);

        await session.StartAsync();
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (transport.Snapshot().Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        var frame = transport.Snapshot().Should().ContainSingle().Subject;
        Packet.Decode(frame).Cn.Value.Should().Be(9015);
        await session.StopAsync();
    }
}
