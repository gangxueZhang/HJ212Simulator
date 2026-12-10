using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using HJ212.Application.Ports;
using HJ212.Application.Services;
using HJ212.Domain.Protocol;
using HJ212.Infrastructure.Codec;
using HJ212.Infrastructure.Logging;
using HJ212.Infrastructure.Networking;
using Xunit;

namespace HJ212.Infrastructure.Tests;

public class EndToEndTests
{
    [Fact]
    public async Task ClientMode_收到2061历史请求应按序返回9011数据9012()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var settings = new SimulatorSettings
        {
            Mode = TransportMode.Client,
            Host = "127.0.0.1",
            Port = port,
            AutoHeartbeat = false,
            AutoReport = false,
            DataUploadNeedAck = false,
            Key = string.Empty
        };

        await using var session = new FieldDeviceSession(
            new TcpClientTransport(), new PacketCodec(), new TestClock(),
            new TraceLog(), new SessionStore(), settings);
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = await listener.AcceptTcpClientAsync(cts.Token);
        var stream = client.GetStream();

        var request = new Packet(Flag.Create(needReply: true), new Qn("20261123120000001"),
            new StCode(StCode.Platform), new CnCode(2061), new Password("123456"),
            new MnCode(MnCode.Sample), "BeginTime=20261123080000;EndTime=20261123080000");
        var outbound = request.Serialize();
        await stream.WriteAsync(outbound, cts.Token);

        var framer = new StreamPacketFramer();
        var buffer = new byte[4096];
        var received = new List<int>();
        while (received.Count < 3 && !cts.IsCancellationRequested)
        {
            var read = await stream.ReadAsync(buffer, cts.Token);
            read.Should().BeGreaterThan(0);
            foreach (var frame in framer.Push(buffer.AsSpan(0, read)))
                received.Add(Packet.Decode(frame).Cn.Value);
        }

        received.Should().Equal(9011, 2061, 9012);
        listener.Stop();
    }

    [Fact]
    public async Task 握手1001应使用现场机ST且FlagD为1_标准C2()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var settings = new SimulatorSettings
        {
            Mode = TransportMode.Client, Host = "127.0.0.1", Port = port,
            AutoHeartbeat = false, AutoReport = false, EnableHandshake = true,
            St = StCode.Water, Key = string.Empty
        };

        await using var session = new FieldDeviceSession(
            new TcpClientTransport(), new PacketCodec(), new TestClock(),
            new TraceLog(), new SessionStore(), settings);
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = await listener.AcceptTcpClientAsync(cts.Token);
        var stream = client.GetStream();
        var framer = new StreamPacketFramer();
        var buffer = new byte[4096];
        Packet? frame = null;
        while (frame is null && !cts.IsCancellationRequested)
        {
            var read = await stream.ReadAsync(buffer, cts.Token);
            read.Should().BeGreaterThan(0);
            frame = framer.Push(buffer.AsSpan(0, read)).Select(f => Packet.Decode(f)).FirstOrDefault();
        }

        frame.Should().NotBeNull();
        frame!.Cn.Value.Should().Be(1001);
        frame.St.Value.Should().Be(StCode.Water, "握手 1001 为现场机上行命令，ST 应为现场机编码（C.2）");
        frame.Flag.NeedReply.Should().BeTrue("1001 需上位机回 9013（C.2 Flag=9）");
        listener.Stop();
    }

    [Fact]
    public async Task 断线时手工发送不应抛异常_后台任务不被异常终止()
    {
        // 指向一个无人监听的端口，连接失败（AutoReconnect=false）。
        var settings = new SimulatorSettings
        {
            Mode = TransportMode.Client,
            Host = "127.0.0.1",
            Port = 1,
            AutoReconnect = false,
            AutoHeartbeat = false,
            AutoReport = false,
            Key = string.Empty
        };

        await using var session = new FieldDeviceSession(
            new TcpClientTransport(), new PacketCodec(), new TestClock(),
            new TraceLog(), new SessionStore(), settings);
        await session.StartAsync();
        await Task.Delay(200); // 等待连接尝试失败

        var packet = new Packet(Flag.Create(needReply: true), new Qn("20261123120000001"),
            new StCode(StCode.Platform), new CnCode(9015), new Password("123456"),
            new MnCode(MnCode.Sample), string.Empty);

        // 断线发送被 SafeTransportSendAsync 吞掉异常，不应向调用者抛出（B2）。
        var act = async () => await session.SendManualAsync(packet);
        await act.Should().NotThrowAsync();

        await session.StopAsync(); // StopAsync 不应因后台任务 faulted 而抛（B2）
    }

    [Fact]
    public async Task 连接后即使配置AutoReport也不得自动定时发送()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var settings = new SimulatorSettings
        {
            Mode = TransportMode.Client, Host = "127.0.0.1", Port = port,
            AutoHeartbeat = false, AutoReport = true, // 故意为 true，验证连接不自动发
            ReportIntervalSeconds = 1, Key = string.Empty
        };
        await using var session = new FieldDeviceSession(
            new TcpClientTransport(), new PacketCodec(), new TestClock(),
            new TraceLog(), new SessionStore(), settings);
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = await listener.AcceptTcpClientAsync(cts.Token);
        var stream = client.GetStream();

        var buffer = new byte[4096];
        using var noAutoSendCts = new CancellationTokenSource(2200); // 大于两个推送周期
        int n;
        try { n = await stream.ReadAsync(buffer, noAutoSendCts.Token); }
        catch (OperationCanceledException) { n = 0; }
        n.Should().Be(0, "连接/监听不应自动启动定时发送，必须由用户手动开启");
        session.IsAutoReportRunning.Should().BeFalse();
        listener.Stop();
    }

    [Fact]
    public async Task 手动开始定时发送达到次数上限后自动停止并通知()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var settings = new SimulatorSettings
        {
            Mode = TransportMode.Client, Host = "127.0.0.1", Port = port,
            AutoHeartbeat = false, ReportIntervalSeconds = 1, ReportCount = 1,
            DataUploadNeedAck = false, Key = string.Empty
        };
        await using var session = new FieldDeviceSession(
            new TcpClientTransport(), new PacketCodec(), new TestClock(),
            new TraceLog(), new SessionStore(), settings);
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var client = await listener.AcceptTcpClientAsync(cts.Token);
        var stream = client.GetStream();
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.AutoReportCompleted += (_, _) => completed.TrySetResult();

        session.SetAutoReport(true);
        session.IsAutoReportRunning.Should().BeTrue();

        var framer = new StreamPacketFramer();
        var buffer = new byte[4096];
        var frames = new List<int>();
        while (frames.Count(f => f == 2011) < 1 && !cts.IsCancellationRequested)
        {
            var read = await stream.ReadAsync(buffer, cts.Token);
            read.Should().BeGreaterThan(0);
            foreach (var frame in framer.Push(buffer.AsSpan(0, read)))
                frames.Add(Packet.Decode(frame).Cn.Value);
        }
        await completed.Task.WaitAsync(cts.Token);
        session.IsAutoReportRunning.Should().BeFalse();
        frames.Count(f => f == 2011).Should().Be(1);
        listener.Stop();
    }

    [Fact]
    public async Task 定时发送使用注入的报文工厂而非硬编码2011()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var settings = new SimulatorSettings
        {
            Mode = TransportMode.Client, Host = "127.0.0.1", Port = port,
            AutoHeartbeat = false, ReportIntervalSeconds = 1, ReportCount = 1,
            DataUploadNeedAck = false, Key = string.Empty
        };
        await using var session = new FieldDeviceSession(
            new TcpClientTransport(), new PacketCodec(), new TestClock(),
            new TraceLog(), new SessionStore(), settings);
        // 模拟界面「报文参数构造」选择 CN=2051
        session.ReportPacketFactory = seq => new Packet(
            Flag.Create(version: Flag.Version2025, needReply: false),
            new Qn(DateTimeOffset.Now.ToString("yyyyMMddHHmmss") + seq.ToString("D3")),
            new StCode(StCode.Water), new CnCode(2051), new Password("123456"),
            new MnCode("MN001"), "DataTime=20261126143000;a00000-Min=16.645");
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var client = await listener.AcceptTcpClientAsync(cts.Token);
        var stream = client.GetStream();
        session.SetAutoReport(true);

        var framer = new StreamPacketFramer();
        var buffer = new byte[4096];
        var frames = new List<int>();
        while (frames.Count == 0 && !cts.IsCancellationRequested)
        {
            var read = await stream.ReadAsync(buffer, cts.Token);
            read.Should().BeGreaterThan(0);
            foreach (var frame in framer.Push(buffer.AsSpan(0, read)))
                frames.Add(Packet.Decode(frame).Cn.Value);
        }
        frames.Should().Contain(2051, "定时发送应使用界面注入的报文工厂（CN=2051）");
        frames.Should().NotContain(2011, "不应再硬编码 2011");
        listener.Stop();
    }

    [Fact]
    public async Task 历史数据上传使用注入的CP工厂而非因子清单()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var settings = new SimulatorSettings
        {
            Mode = TransportMode.Client, Host = "127.0.0.1", Port = port,
            AutoHeartbeat = false, AutoReport = false, DataUploadNeedAck = false,
            Key = string.Empty
        };
        await using var session = new FieldDeviceSession(
            new TcpClientTransport(), new PacketCodec(), new TestClock(),
            new TraceLog(), new SessionStore(), settings);
        // 模拟界面「报文参数构造」页 CP 注入。
        session.DataUploadCpFactory = cn => $"DataTime=20261126143000;PolId=ui01001;ui01001-Rtd=8.88";
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = await listener.AcceptTcpClientAsync(cts.Token);
        var stream = client.GetStream();

        var request = new Packet(Flag.Create(needReply: true), new Qn("20261123120000001"),
            new StCode(StCode.Platform), new CnCode(2061), new Password("123456"),
            new MnCode(MnCode.Sample), "BeginTime=20261123080000;EndTime=20261123080000");
        await stream.WriteAsync(request.Serialize(), cts.Token);

        var framer = new StreamPacketFramer();
        var buffer = new byte[4096];
        Packet? dataPacket = null;
        while (dataPacket is null && !cts.IsCancellationRequested)
        {
            var read = await stream.ReadAsync(buffer, cts.Token);
            read.Should().BeGreaterThan(0);
            dataPacket = framer.Push(buffer.AsSpan(0, read))
                .Select(f => Packet.Decode(f)).FirstOrDefault(p => p.Cn.Value == 2061);
        }

        dataPacket.Should().NotBeNull();
        dataPacket!.Cp.Should().Contain("ui01001-Rtd=8.88");
        dataPacket.Cp.Should().NotContain("a01011-");
        listener.Stop();
    }

    [Fact]
    public async Task 收到CRC错误的帧应记录含CRC值对比的诊断日志()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var settings = new SimulatorSettings
        {
            Mode = TransportMode.Client, Host = "127.0.0.1", Port = port,
            AutoHeartbeat = false, AutoReport = false, Key = string.Empty
        };
        var log = new TraceLog();
        await using var session = new FieldDeviceSession(
            new TcpClientTransport(), new PacketCodec(), new TestClock(),
            log, new SessionStore(), settings);
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = await listener.AcceptTcpClientAsync(cts.Token);
        var stream = client.GetStream();

        // 用真实报文篡改 CRC 字段，构造 CRC 校验失败帧。
        var good = Encoding.ASCII.GetString(new Packet(Flag.Create(), new Qn("20261125105704637"),
            new StCode("91"), new CnCode(9011), new Password("123456"),
            new MnCode("010000A8900016F000169DC0"), "QnRtn=9").Serialize());
        var declaredCrc = good[^6..^2];
        var badCrc = declaredCrc == "2580" ? "06F5" : "2580";
        var bad = Encoding.ASCII.GetBytes(good[..^6] + badCrc + "\r\n");
        await stream.WriteAsync(bad, cts.Token);

        LogEntry? error = null;
        using var probe = new CancellationTokenSource(3000);
        while (error is null && !probe.IsCancellationRequested)
        {
            error = log.Recent(50).FirstOrDefault(e => e.Direction == LogDirection.Error
                && e.CnName == "解析失败");
            if (error is null) await Task.Delay(30, probe.Token);
        }

        error.Should().NotBeNull("CRC 失败的帧应写入解析失败日志");
        error!.Cn.Should().Be(9011, "即使 CRC 失败也应从帧中提取 CN 便于定位");
        error.Diagnostic.Should().NotBeNullOrEmpty("应记录结构化诊断而不是空泛文案");
        error.Diagnostic.Should().Contain("失败阶段：CRC 校验");
        error.Diagnostic.Should().Contain("CRC 声明值：" + badCrc);
        error.Diagnostic.Should().Contain("本地重算：" + declaredCrc);
        listener.Stop();
    }

    [Fact]
    public async Task 按MN隔离_一台更新密钥后另一台用旧密钥的帧仍能解析()
    {
        const string initialKey = "0000000000000000";
        const string mnA = "010000A8900016F000169DC0";
        const string mnB = "MN001";

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var settings = new SimulatorSettings
        {
            Mode = TransportMode.Client, Host = "127.0.0.1", Port = port,
            AutoHeartbeat = false, AutoReport = false, DataUploadNeedAck = false,
            Key = initialKey
        };
        var log = new TraceLog();
        await using var session = new FieldDeviceSession(
            new TcpClientTransport(), new PacketCodec(), new TestClock(),
            log, new SessionStore(), settings);
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = await listener.AcceptTcpClientAsync(cts.Token);
        var stream = client.GetStream();
        var keyBytes = Encoding.ASCII.GetBytes(initialKey);

        // 第一帧：MN A 的 1014 下发，携带 NewSK，处理后会切换密钥。
        var frameA = new Packet(Flag.Create(needReply: true), new Qn("20261126060402716"),
            new StCode("31"), new CnCode(1014), new Password("123456"),
            new MnCode(mnA), "SKCreateTime=20261126060402000,NewSK=ABCDEF1234567890")
            .Serialize(new HJ212.Infrastructure.Crypto.Sm4Cipher(), keyBytes);
        await stream.WriteAsync(frameA, cts.Token);

        // 等 MN A 的密钥更新真正生效（会话发出 9011+9012 应答）。
        var framer = new StreamPacketFramer();
        var buffer = new byte[4096];
        using var probe = new CancellationTokenSource(5000);
        while (log.Recent(50).Count(e => e.Direction == LogDirection.Sent && e.Cn == 9012) < 1
               && !probe.IsCancellationRequested)
        {
            if (stream.DataAvailable) await stream.ReadAsync(buffer, probe.Token);
            await Task.Delay(20, probe.Token);
        }

        // 第二帧：MN B 仍用初始密钥加密的 1014，应能正常解析，不受 MN A 更新影响。
        var frameB = new Packet(Flag.Create(needReply: true), new Qn("20261126060321918"),
            new StCode("31"), new CnCode(1014), new Password("123456"),
            new MnCode(mnB), "SKCreateTime=20261126060321000,NewSK=9999999999999999")
            .Serialize(new HJ212.Infrastructure.Crypto.Sm4Cipher(), keyBytes);
        await stream.WriteAsync(frameB, cts.Token);

        using var probe2 = new CancellationTokenSource(5000);
        LogEntry? receivedB = null;
        while (receivedB is null && !probe2.IsCancellationRequested)
        {
            receivedB = log.Recent(50).FirstOrDefault(e => e.Direction == LogDirection.Received
                && e.Qn == "20261126060321918");
            if (receivedB is null) await Task.Delay(20, probe2.Token);
        }

        receivedB.Should().NotBeNull("MN B 的帧应被正常解析");
        receivedB!.Cn.Should().Be(1014);
        log.Recent(50).Should().NotContain(e => e.CnName == "解析失败"
            && e.Raw != null && e.Raw.Contains("MN001", StringComparison.Ordinal));
        listener.Stop();
    }

    private sealed class TestClock : IClock
    {
        public DateTimeOffset Now => DateTimeOffset.UtcNow;
    }
}
