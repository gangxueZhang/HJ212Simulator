using FluentAssertions;
using HJ212.Application.Ports;
using HJ212.Application.Services;
using HJ212.Domain.Protocol;
using HJ212.Domain.Session;
using HJ212.Domain.Simulation;
using Xunit;

namespace HJ212.Application.Tests;

internal sealed class FixedClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset Now { get; } = now;
}

internal sealed class CollectLog : ITraceLog
{
    public List<LogEntry> Entries { get; } = [];
    public event EventHandler<LogEntry>? EntryAdded;

    public void Write(LogEntry entry)
    {
        Entries.Add(entry);
        EntryAdded?.Invoke(this, entry);
    }

    public IReadOnlyList<LogEntry> Recent(int count = 500) => Entries.TakeLast(count).ToList();
}

public class CommandDispatcherTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    private static Station Station() => new("测试现场机", MnCode.Sample, "123456", StCode.Air,
        [new Factor("a01011", "二氧化硫", new DataType("N5.1"), new ValueProfile(1.35, 0.1, 0.01, 300))]);

    private static Packet Request(int cn, string cp = "") => new(
        Flag.Create(needReply: true), new Qn("20261123120000001"), new StCode(StCode.Platform),
        new CnCode(cn), new Password("123456"), new MnCode(MnCode.Sample), cp);

    [Fact]
    public void Dispatch_2011请求应按9011和9012应答()
    {
        var sessions = new SessionStore();
        var dispatcher = new CommandDispatcher(new FixedClock(Now), sessions, new CollectLog());
        var result = dispatcher.Dispatch(Request(2011), Station(), new SimulatorSettings());

        result.Accepted.Should().BeTrue();
        result.Messages.Select(x => x.Packet.Cn.Value).Should().Equal(9011, 9012);
        result.Messages.Should().OnlyContain(x => x.Packet.Qn.Value == "20261123120000001");
    }

    [Fact]
    public void Dispatch_密码错误应返回QnRtn3_标准表9()
    {
        var dispatcher = new CommandDispatcher(new FixedClock(Now), new SessionStore(), new CollectLog());
        var bad = new Packet(Request(2011).Flag, Request(2011).Qn, new StCode("91"), new CnCode(2011),
            new Password("wrong"), new MnCode(MnCode.Sample), "");
        var result = dispatcher.Dispatch(bad, Station(), new SimulatorSettings());

        result.Accepted.Should().BeFalse();
        result.Messages.Should().ContainSingle();
        result.Messages[0].Packet.Cp.Should().Be("QnRtn=3");
    }

    [Fact]
    public void Dispatch_MN错误应返回QnRtn4_未注册CN应返回QnRtn8_标准表9()
    {
        var dispatcher = new CommandDispatcher(new FixedClock(Now), new SessionStore(), new CollectLog());
        var station = Station();

        var badMn = new Packet(Request(2011).Flag, Request(2011).Qn, new StCode("91"), new CnCode(2011),
            new Password("123456"), new MnCode("999999999999999999999999"), "");
        dispatcher.Dispatch(badMn, station, new SimulatorSettings()).Messages[0].Packet.Cp.Should().Be("QnRtn=4");

        var unknown = dispatcher.Dispatch(Request(9999), station, new SimulatorSettings());
        unknown.Messages[0].Packet.Cp.Should().Be("QnRtn=8");
    }

    [Fact]
    public void Dispatch_1011应返回现场机时间()
    {
        var dispatcher = new CommandDispatcher(new FixedClock(Now), new SessionStore(), new CollectLog());
        var result = dispatcher.Dispatch(Request(1011), Station(), new SimulatorSettings());
        result.Messages.Select(x => x.Packet.Cn.Value).Should().Equal(9011, 1011, 9012);
        result.Messages[1].Packet.Cp.Should().Contain("SystemTime=20261123120000");
    }

    [Fact]
    public void Dispatch_3018_3019_3020应使用可配置应答CP模板而非硬编码()
    {
        var settings = new SimulatorSettings
        {
            ResponseCp3018 = "PolId={PolId:a01011};Stime=99",
            ResponseCp3019 = "PolId={PolId:a01011};{PolId:a01011}-SN=CUSTOM-SN-0001",
            ResponseCp3020 = "DataTime=20261123120000;PolId={PolId:a01011};i11001-Info=//自定义工况//"
        };
        var dispatcher = new CommandDispatcher(new FixedClock(Now), new SessionStore(), new CollectLog());

        var s18 = dispatcher.Dispatch(Request(3018), Station(), settings);
        var s19 = dispatcher.Dispatch(Request(3019, "PolId=w01018"), Station(), settings);
        var s20 = dispatcher.Dispatch(Request(3020), Station(), settings);

        // 未带 PolId 时用模板默认值；请求带 PolId 时优先；Stime/SN/Info 全部取模板而非旧硬编码值。
        s18.Messages[1].Packet.Cp.Should().Contain("PolId=a01011").And.Contain("Stime=99");
        s19.Messages[1].Packet.Cp.Should().Contain("PolId=w01018").And.Contain("w01018-SN=CUSTOM-SN-0001");
        s20.Messages[1].Packet.Cp.Should().Contain("PolId=a01011").And.Contain("i11001-Info=//自定义工况//");
        s18.Messages[1].Packet.Cp.Should().NotContain("Stime=40");
        s19.Messages[1].Packet.Cp.Should().NotContain("6970000000001ABCDEFG1234");
        s20.Messages[1].Packet.Cp.Should().NotContain("//清洗管路//");
    }

    [Fact]
    public void Dispatch_历史数据上传_注入CP工厂时应用构造页CP()
    {
        var dispatcher = new CommandDispatcher(new FixedClock(Now), new SessionStore(), new CollectLog())
        {
            DataUploadCpFactory = cn => "DataTime=20261123080000;CustomCn=" + cn + "-Rtd=9.99"
        };

        var result = dispatcher.Dispatch(Request(2051, "BeginTime=20261123100000"), Station(), new SimulatorSettings());

        var data = result.Messages[1].Packet;
        data.Cn.Value.Should().Be(2051);
        // 工厂 CP 原样使用：不按因子清单生成、不使用请求 BeginTime 覆盖 DataTime。
        data.Cp.Should().Contain("CustomCn=2051-Rtd=9.99");
        data.Cp.Should().Contain("DataTime=20261123080000");
        data.Cp.Should().NotContain("DataTime=20261123100000");
        data.Cp.Should().NotContain("a01011-");
    }

    [Fact]
    public void Dispatch_历史数据上传_未注入工厂时仍用内置因子清单()
    {
        var dispatcher = new CommandDispatcher(new FixedClock(Now), new SessionStore(), new CollectLog());

        var result = dispatcher.Dispatch(Request(2051, "BeginTime=20261123080000"), Station(), new SimulatorSettings());

        var data = result.Messages[1].Packet;
        data.Cp.Should().Contain("a01011-");
        data.Cp.Should().Contain("DataTime=20261123080000"); // 请求 BeginTime 覆盖内置 DataTime。
    }

    [Fact]
    public void Dispatch_3019空PolId和空模板仍生成合法字段名()
    {
        var settings = new SimulatorSettings { ResponseCp3019 = "  " };
        var dispatcher = new CommandDispatcher(new FixedClock(Now), new SessionStore(), new CollectLog());

        var withEmpty = dispatcher.Dispatch(Request(3019, "PolId="), Station(), settings);
        var withNone = dispatcher.Dispatch(Request(3019), Station(), settings);

        // 空模板回退到标准示例，不能出现 PolId=;-SN= 这种非法字段名。
        withEmpty.Messages[1].Packet.Cp.Should().Be("PolId=w01018;w01018-SN=6970000000001ABCDEFG1234");
        withNone.Messages[1].Packet.Cp.Should().Be("PolId=w01018;w01018-SN=6970000000001ABCDEFG1234");
    }

    [Fact]
    public void Dispatch_应答模板_PolId优先请求值且支持默认值()
    {
        var settings = new SimulatorSettings { ResponseCp3018 = "PolId={PolId:a01011};Stime=77" };
        var dispatcher = new CommandDispatcher(new FixedClock(Now), new SessionStore(), new CollectLog());

        var withRequest = dispatcher.Dispatch(Request(3018, "PolId=w01018"), Station(), settings);
        var withoutRequest = dispatcher.Dispatch(Request(3018), Station(), settings);

        withRequest.Messages[1].Packet.Cp.Should().Be("PolId=w01018;Stime=77");
        withoutRequest.Messages[1].Packet.Cp.Should().Be("PolId=a01011;Stime=77");
    }

    [Fact]
    public void Dispatch_应答模板_Now14使用当前时间()
    {
        var settings = new SimulatorSettings
        {
            ResponseCp3020 = "DataTime={Now14};PolId={PolId};i11001-Info=X"
        };
        var dispatcher = new CommandDispatcher(new FixedClock(Now), new SessionStore(), new CollectLog());

        var result = dispatcher.Dispatch(Request(3020), Station(), settings);

        result.Messages[1].Packet.Cp.Should().Be("DataTime=20261123120000;PolId=w01018;i11001-Info=X");
    }

    [Fact]
    public void Dispatch_重复9014只确认一次()
    {
        // 多分包场景：交互在全部确认前一直存活，重复 9014 不能提前发下一包。
        var sessions = new SessionStore();
        var dispatcher = new CommandDispatcher(new FixedClock(Now), sessions, new CollectLog());
        var station = new Station("测试现场机", MnCode.Sample, "123456", StCode.Air,
            Enumerable.Range(0, 60)
                .Select(i => new Factor($"a01{i:D4}", "二氧化硫", new DataType("N5.1"),
                    new ValueProfile(1.35, 0.1, 0.01, 300)))
                .ToArray());
        var first = dispatcher.Dispatch(Request(2061, "BeginTime=20261123080000"), station, new SimulatorSettings());
        var dataQn = first.Messages[1].Packet.Qn.Value;

        var ack1 = dispatcher.Dispatch(Interactive9014(dataQn), station, new SimulatorSettings());
        var ack2 = dispatcher.Dispatch(Interactive9014(dataQn), station, new SimulatorSettings());

        ack1.Messages.Select(m => m.Packet.Cn.Value).Should().Contain(2061, "首个 9014 触发下一分包");
        ack2.Messages.Should().BeEmpty("重复 9014 应被忽略，不能提前发再下一包");
        ack2.Note.Should().Contain("重复 9014");
    }

    [Fact]
    public void FragmentationCoordinator_DataTime不在首位时每包只保留一个()
    {
        var factor = string.Join(';', Enumerable.Range(0, 60).Select(i => $"a01011-{i}=1.0,a01011-Flag=N"));
        var source = new Packet(Flag.Create(needReply: true), new Qn("20261123120000001"),
            new StCode(StCode.Air), new CnCode(2051), new Password("123456"),
            new MnCode(MnCode.Sample), "PolId=w01018;DataTime=20261123120000;" + factor);

        var fragments = FragmentationCoordinator.Split(source);

        fragments.Should().HaveCountGreaterThan(1);
        fragments.Should().OnlyContain(f =>
            f.Cp.Split(new[] { ';' }).Count(x => x.StartsWith("DataTime=", StringComparison.Ordinal)) == 1);
    }

    private static Packet Interactive9014(string qn) => new(
        Flag.Create(), new Qn(qn), new StCode(StCode.Platform), new CnCode(9014),
        new Password("123456"), new MnCode(MnCode.Sample), string.Empty);

    [Fact]
    public void FragmentationCoordinator_应在数据项边界切片()
    {
        var factor = string.Join(';', Enumerable.Range(0, 60).Select(i => $"a01011-{i}=1.0,a01011-Flag=N"));
        var source = new Packet(Flag.Create(needReply: true), new Qn("20261123120000001"),
            new StCode(StCode.Air), new CnCode(2051), new Password("123456"),
            new MnCode(MnCode.Sample), "DataTime=20261123120000;" + factor);

        var fragments = FragmentationCoordinator.Split(source);

        fragments.Count.Should().BeGreaterThan(1);
        fragments[0].Fragment.Should().Be(new PnumPno(fragments.Count, 1));
        fragments[^1].Fragment!.Value.IsLast.Should().BeTrue();
        fragments.All(f => f.Flag.HasFragment).Should().BeTrue();
        fragments.All(f => f.Flag.NeedReply).Should().BeTrue();
        fragments.All(f => f.BuildPlainDataSegment().Length <= 1024).Should().BeTrue();
        // 每个分包都要带 DataTime（标准附录 C.57/C.58），故 61 数据项 + (分包数-1) 个重复 DataTime。
        fragments.All(f => f.Cp.Contains("DataTime=20261123120000")).Should().BeTrue();
        fragments.SelectMany(f => f.Cp.Split(';')).Count().Should().Be(61 + fragments.Count - 1);
    }

    [Fact]
    public void FragmentationCoordinator_分包QN应为17位且在源QN上顺延()
    {
        var factor = string.Join(';', Enumerable.Range(0, 60).Select(i => $"a01011-{i}=1.0,a01011-Flag=N"));
        var source = new Packet(Flag.Create(needReply: true), new Qn("20261123120000001"),
            new StCode(StCode.Air), new CnCode(2051), new Password("123456"),
            new MnCode(MnCode.Sample), "DataTime=20261123120000;" + factor);

        var fragments = FragmentationCoordinator.Split(source);

        // 标准附录 C.57/C.58：每包 QN 为 17 位时间戳，在源 QN 基础上顺延且不重复。
        fragments.Should().OnlyContain(f => f.Qn.Value.Length == 17);
        fragments.Select(f => f.Qn.Value).Should().OnlyHaveUniqueItems();
        fragments[0].Qn.Value.Should().Be("20261123120000102");
        fragments[1].Qn.Value.Should().Be("20261123120000103");
    }

    [Fact]
    public void Dispatch_2017收到9015应按当前版本拒绝而非回心跳通知()
    {
        var dispatcher = new CommandDispatcher(new FixedClock(Now), new SessionStore(), new CollectLog());
        var settings = new SimulatorSettings { ProtocolVersion = Flag.Version2017 };

        var result = dispatcher.Dispatch(Request(9015), Station(), settings);

        result.Accepted.Should().BeFalse();
        result.Messages.Select(x => x.Packet.Cn.Value).Should().Equal(9011);
        result.Messages[0].Packet.Cp.Should().Be("QnRtn=8");
    }

    [Fact]
    public void Dispatch_2005的1001应按设置命令处理而非2025硬件序号通知()
    {
        var dispatcher = new CommandDispatcher(new FixedClock(Now), new SessionStore(), new CollectLog());
        var settings = new SimulatorSettings { ProtocolVersion = Flag.Version2005 };

        var result = dispatcher.Dispatch(Request(1001), Station(), settings);

        result.Messages.Select(x => x.Packet.Cn.Value).Should().Equal(9011, 9012);
        result.Messages.Should().NotContain(x => x.Packet.Cn.Value == 9013);
    }

    [Fact]
    public void Dispatch_2005的1021应返回该版报警门限模板()
    {
        var dispatcher = new CommandDispatcher(new FixedClock(Now), new SessionStore(), new CollectLog());
        var settings = new SimulatorSettings { ProtocolVersion = Flag.Version2005 };

        var result = dispatcher.Dispatch(Request(1021, "PolId=101"), Station(), settings);

        result.Messages.Select(x => x.Packet.Cn.Value).Should().Equal(9011, 1021, 9012);
        result.Messages[1].Packet.Cp.Should().Be("101-LowValue=1.1,101-UpValue=9.9");
    }

    [Fact]
    public void Dispatch_2025收到2017旧命令3017应拒绝()
    {
        var dispatcher = new CommandDispatcher(new FixedClock(Now), new SessionStore(), new CollectLog());
        var settings = new SimulatorSettings { ProtocolVersion = Flag.Version2025 };

        var result = dispatcher.Dispatch(Request(3017), Station(), settings);

        result.Accepted.Should().BeFalse();
        result.Messages[0].Packet.Cp.Should().Be("QnRtn=8");
    }
}
