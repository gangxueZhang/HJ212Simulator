using FluentAssertions;
using HJ212.Application.Ports;
using HJ212.Application.Services;
using HJ212.Domain.Protocol;
using HJ212.Domain.Session;
using HJ212.Domain.Simulation;
using Xunit;

namespace HJ212.Application.Tests;

/// <summary>按 HJ 212—2025 附录 C.1、C.2 校验命令与分包应答流程。</summary>
public class CommandFlowTests
{
    private const string RequestQn = "20261123120000001";
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    private static Station MakeStation(int factorCount = 1) => new("测试现场机", MnCode.Sample, "123456", StCode.Air,
        Enumerable.Range(0, factorCount)
            .Select(i => new Factor($"a01{i:D4}", "二氧化硫", new DataType("N5.1"),
                new ValueProfile(1.35, 0.1, 0.01, 300)))
            .ToArray());

    private static Packet Request(int cn, string cp = "") => new(
        Flag.Create(needReply: true), new Qn(RequestQn), new StCode(StCode.Platform),
        new CnCode(cn), new Password("123456"), new MnCode(MnCode.Sample), cp);

    private static Packet Interactive(int cn, string qn) => new(
        Flag.Create(), new Qn(qn), new StCode(StCode.Platform), new CnCode(cn),
        new Password("123456"), new MnCode(MnCode.Sample), string.Empty);

    private static (CommandDispatcher Dispatcher, SessionStore Sessions, SimulatorSettings Settings) Create()
    {
        var sessions = new SessionStore();
        var settings = new SimulatorSettings();
        return (new CommandDispatcher(new FixedClock(Now), sessions, new CollectLog()), sessions, settings);
    }

    [Fact]
    public void C14_取实时数据只回9011和9012() // 实时数据由定时上传产生，请求本身不附带数据
    {
        var (dispatcher, _, _) = Create();
        var result = dispatcher.Dispatch(Request(2011), MakeStation(), new SimulatorSettings());

        result.Messages.Select(m => m.Packet.Cn.Value).Should().Equal(9011, 9012);
        result.Messages.Should().OnlyContain(m => m.Packet.Qn.Value == RequestQn);
        result.Messages[0].Packet.Cp.Should().Be("QnRtn=1");
        result.Messages[1].Packet.Cp.Should().Be("ExeRtn=1");
    }

    [Fact]
    public void C4_提取时间响应字段为SystemTime且沿用请求QN()
    {
        var (dispatcher, _, _) = Create();
        var result = dispatcher.Dispatch(Request(1011, "PolId=w01018"), MakeStation(), new SimulatorSettings());

        result.Messages.Select(m => m.Packet.Cn.Value).Should().Equal(9011, 1011, 9012);
        result.Messages[1].Packet.Cp.Should().Contain("SystemTime=20261123120000");
        result.Messages[1].Packet.Cp.Should().NotContain("DataTime");
        result.Messages[1].Packet.St.Value.Should().Be(StCode.Air);
        result.Messages[0].Packet.St.Value.Should().Be(StCode.Platform);
        result.Messages.Should().OnlyContain(m => m.Packet.Qn.Value == RequestQn);
    }

    [Fact]
    public void C9C11_间隔响应字段为RtdInterval和MinInterval()
    {
        var (dispatcher, _, _) = Create();
        var rtd = dispatcher.Dispatch(Request(1061), MakeStation(), new SimulatorSettings());
        var min = dispatcher.Dispatch(Request(1063), MakeStation(), new SimulatorSettings());

        rtd.Messages[1].Packet.Cp.Should().Be("RtdInterval=10");
        min.Messages[1].Packet.Cp.Should().Be("MinInterval=60");
    }

    [Fact]
    public void C7_1014获取新密钥只回9013且CP为空()
    {
        var (dispatcher, _, _) = Create();
        var result = dispatcher.Dispatch(Request(1014, "SKCreateTime=20261123120000000"), MakeStation(), new SimulatorSettings());

        result.Messages.Should().ContainSingle();
        result.Messages[0].Packet.Cn.Value.Should().Be(9013);
        result.Messages[0].Packet.Cp.Should().BeEmpty();
        result.Messages[0].Packet.Qn.Value.Should().Be(RequestQn);
    }

    [Fact]
    public void C8_1014下发新密钥应固定CP更新密钥并回9011和9012()
    {
        var (dispatcher, _, settings) = Create();
        var station = MakeStation();
        var cp = "SKCreateTime=20261123120000000,NewSK=ABCDEF1234567890";
        var result = dispatcher.Dispatch(Request(1014, cp), station, settings);

        result.Messages.Select(m => m.Packet.Cn.Value).Should().Equal(9011, 9012);
        result.Messages.Should().OnlyContain(m => m.Packet.Qn.Value == RequestQn);
        station.Keys.CurrentKey.Should().Be("ABCDEF1234567890");
        settings.Key.Should().Be("ABCDEF1234567890");
        settings.InitialKey.Should().Be("0000000000000000", "1014 只改运行时密钥，不能污染初始密钥，否则重连后按 MN 隔离失效");
        result.Note.Should().NotContain("ABCDEF1234567890");
    }

    [Fact]
    public void C8_新密钥非16位应拒绝更新并回ExeRtn2()
    {
        var (dispatcher, _, settings) = Create();
        var station = MakeStation();
        var result = dispatcher.Dispatch(Request(1014, "SKCreateTime=20261123120000000,NewSK=123"), station, settings);

        station.Keys.CurrentKey.Should().Be("0000000000000000");
        settings.Key.Should().Be("0000000000000000");
        result.Messages[1].Packet.Cp.Should().Be("ExeRtn=2");
    }

    [Fact]
    public void C56_有应答无分包_9014使用数据QN且之后才回9012()
    {
        var (dispatcher, _, _) = Create();
        var first = dispatcher.Dispatch(Request(2061, "BeginTime=20261123080000;EndTime=20261123080000"),
            MakeStation(), new SimulatorSettings());

        first.Messages.Select(m => m.Packet.Cn.Value).Should().Equal(9011, 2061);
        var data = first.Messages[1].Packet;
        data.Flag.Should().Be(Flag.Create(needReply: true));
        data.Fragment.Should().BeNull();
        data.Cp.Should().Contain("DataTime=20261123080000");
        data.Qn.Value.Should().NotBe(RequestQn);

        var ack = dispatcher.Dispatch(Interactive(9014, data.Qn.Value), MakeStation(), new SimulatorSettings());
        ack.Messages.Should().ContainSingle();
        ack.Messages[0].Packet.Cn.Value.Should().Be(9012);
        ack.Messages[0].Packet.Qn.Value.Should().Be(RequestQn);
    }

    [Fact]
    public void C55_无应答无分包_立即回9012且不等待9014()
    {
        var settings = new SimulatorSettings { DataUploadNeedAck = false };
        var (dispatcher, _, _) = Create();
        var result = dispatcher.Dispatch(Request(2061, "BeginTime=20261123080000;EndTime=20261123080000"),
            MakeStation(), settings);

        result.Messages.Select(m => m.Packet.Cn.Value).Should().Equal(9011, 2061, 9012);
        result.Messages[1].Packet.Flag.Should().Be(Flag.Create(needReply: false));
    }

    [Fact]
    public void C58_有应答有分包_每包各自等9014最后才回9012()
    {
        var (dispatcher, _, _) = Create();
        var station = MakeStation(60);
        var request = Request(2061, "BeginTime=20261123080000;EndTime=20261123090000");
        var first = dispatcher.Dispatch(request, station, new SimulatorSettings());

        first.Messages.Select(m => m.Packet.Cn.Value).Should().Equal(9011, 2061);
        var frag1 = first.Messages[1].Packet;
        frag1.Flag.Should().Be(Flag.Create(needReply: true, hasFragment: true));
        frag1.Fragment.Should().Be(new PnumPno(frag1.Fragment!.Value.Total, 1));
        var total = frag1.Fragment.Value.Total;
        total.Should().BeGreaterThan(1);

        var current = frag1;
        for (var index = 1; index < total; index++)
        {
            var ack = dispatcher.Dispatch(Interactive(9014, current.Qn.Value), station, new SimulatorSettings());
            ack.Messages.Should().ContainSingle();
            current = ack.Messages[0].Packet;
            current.Cn.Value.Should().Be(2061);
            current.Fragment.Should().Be(new PnumPno(total, index + 1));
        }

        var finalAck = dispatcher.Dispatch(Interactive(9014, current.Qn.Value), station, new SimulatorSettings());
        finalAck.Messages.Should().ContainSingle();
        finalAck.Messages[0].Packet.Cn.Value.Should().Be(9012);
        finalAck.Messages[0].Packet.Qn.Value.Should().Be(RequestQn);
    }

    [Fact]
    public void C57_无应答有分包_各包连发并立即回9012()
    {
        var settings = new SimulatorSettings { DataUploadNeedAck = false };
        var (dispatcher, _, _) = Create();
        var result = dispatcher.Dispatch(Request(2061, "BeginTime=20261123080000;EndTime=20261123090000"),
            MakeStation(60), settings);

        var dataPackets = result.Messages.Skip(1).Take(result.Messages.Count - 2).ToArray();
        dataPackets.Should().HaveCountGreaterThan(1);
        dataPackets.Should().OnlyContain(m => m.Packet.Cn.Value == 2061);
        result.Messages[^1].Packet.Cn.Value.Should().Be(9012);
        dataPackets[0].Packet.Flag.Should().Be(Flag.Create(needReply: false, hasFragment: true));
        dataPackets[0].Packet.Fragment.Should().Be(new PnumPno(dataPackets.Length, 1));
        dataPackets[^1].Packet.Fragment.Should().Be(new PnumPno(dataPackets.Length, dataPackets.Length));
    }

    [Fact]
    public void 分包数据QN应登记到会话库_9014可按数据QN关联()
    {
        var (dispatcher, sessions, _) = Create();
        var first = dispatcher.Dispatch(Request(2061, "BeginTime=20261123080000;EndTime=20261123090000"),
            MakeStation(60), new SimulatorSettings());
        var dataQn = first.Messages[1].Packet.Qn.Value;

        sessions.Get(dataQn).Should().BeNull();
        sessions.GetByDataQn(dataQn).Should().NotBeNull();
        sessions.GetByDataQn(dataQn)!.RequestQn.Should().Be(RequestQn);
    }
}
