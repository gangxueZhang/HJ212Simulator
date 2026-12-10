using FluentAssertions;
using HJ212.Domain.Commands;
using HJ212.Domain.Simulation;
using Xunit;

namespace HJ212.Domain.Tests;

public class CommandCpCatalogTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void C1014_应按方向区分两种固定CP()
    {
        var up = CommandCpCatalog.Find("1014-up")!.RenderCp(Now);
        var down = CommandCpCatalog.Find("1014-down")!.RenderCp(Now, "ABCDEF1234567890");

        up.Should().Be("SKCreateTime=20261123120000000");
        down.Should().Be("SKCreateTime=20261123120000000,NewSK=ABCDEF1234567890");
        up.Should().NotContain("NewSK");
    }

    [Fact]
    public void 附录C命令应使用标准字段名()
    {
        CommandCpCatalog.Find("1011")!.RenderCp(Now).Should().Be("PolId=w01018");
        CommandCpCatalog.Find("1061")!.CpTemplate.Should().BeEmpty();
        CommandCpCatalog.Find("1062")!.CpTemplate.Should().Be("RtdInterval=30");
        CommandCpCatalog.Find("1063")!.CpTemplate.Should().BeEmpty();
        CommandCpCatalog.Find("1072")!.CpTemplate.Should().Be("NewPW=654321");
        CommandCpCatalog.Find("2061-request")!.CpTemplate.Should()
            .Be("BeginTime={BeginHour};EndTime={EndHour}");
    }

    [Fact]
    public void 未给出固定CP的命令应明确标记为可编辑()
    {
        var free = CommandCpCatalog.All.First(v => v.Cn == 3014);
        free.IsFixedCp.Should().BeFalse();
        free.CpTemplate.Should().BeEmpty();
    }

    [Theory]
    // 固定字段命令：数据区由标准锁定，禁止插入附录 B 监测点位。
    [InlineData("1014-up")]  // 获取新密钥：仅 SKCreateTime
    [InlineData("1011-upload")] // 上传系统时间：仅 SystemTime
    [InlineData("1013")]        // 时间校准请求：仅 PolId
    [InlineData("1061-upload")] // 上传实时数据间隔：仅 RtdInterval
    [InlineData("1063-upload")] // 上传分钟数据间隔：仅 MinInterval
    [InlineData("2081")]        // 开机时间：DataTime;RestartTime
    [InlineData("3018-upload")] // 出样时长：PolId;Stime
    [InlineData("3019-upload")] // 设备唯一标识：PolId;SN
    [InlineData("3020-upload")] // 现场机信息：DataTime;InfoId-Info
    [InlineData("9015")]        // 心跳：CP 为空
    public void 固定字段命令禁止插入监测点位(string id)
    {
        var variant = CommandCpCatalog.Find(id);
        variant.Should().NotBeNull();
        variant!.IsFixedCp.Should().BeTrue();
        variant.IsPointInsertionAllowed.Should().BeFalse($"{id} 的数据区由标准固定");
    }

    [Theory]
    // 数据上传类命令：数据区由监测点位/设备字段构成，允许按点位增删。
    [InlineData("2011-upload")]
    [InlineData("2013-upload")]
    [InlineData("2021-upload")]
    [InlineData("2031-upload")]
    [InlineData("2051-upload")]
    [InlineData("2061-upload")]
    [InlineData("2111")]
    public void 数据上传命令允许插入监测点位(string id)
    {
        var variant = CommandCpCatalog.Find(id);
        variant.Should().NotBeNull();
        variant!.IsPointInsertionAllowed.Should().BeTrue($"{id} 承载监测数据");
    }

    [Fact]
    public void 自由编辑命令允许插入监测点位()
    {
        var free = CommandCpCatalog.All.First(v => v.Cn == 3014);
        free.IsPointInsertionAllowed.Should().BeTrue("CP 未被标准固定时可自由编辑");
    }

    [Theory]
    [InlineData("2011-upload", "Rtd", "Flag")]
    [InlineData("2013-upload", "SampleTime", "Avg", "Flag")]
    [InlineData("2021-upload", "RS")]
    [InlineData("2031-upload", "Cou", "Avg", "Flag")]
    [InlineData("2041-upload", "RT")]
    [InlineData("2051-upload", "Min", "Avg", "Max", "Flag")]
    [InlineData("2052-upload", "Data")]
    [InlineData("2061-upload", "Cou", "Avg", "Flag")]
    [InlineData("2062-upload", "SampleRd", "StandardValue", "ResultType")]
    [InlineData("2111", "Avg")]
    public void 插入点位的字段后缀应跟随当前命令模板(string id, params string[] expected)
    {
        var variant = CommandCpCatalog.Find(id);
        variant.Should().NotBeNull();
        variant!.PointFieldSuffixes.Should().Equal(expected,
            "插入监测点位必须按当前命令的附录 C 字段语义生成，不能一律写死 Rtd");
    }

    [Fact]
    public void 实时数据命令示例点位应按ST类别适配而非写死废水点位()
    {
        var variant = CommandCpCatalog.Find("2011-upload")!;

        // 大气环境污染源 ST=31 → Gas 类 a 开头废气点位
        var air = variant.RenderCp(Now, st: "31");
        air.Should().Contain("a00000-Rtd", "ST=31 应取废气点位");
        air.Should().NotContain("w01018", "不应残留废水示例点位");
        air.Should().NotContain("w19102");
        air.Should().NotContain("w01001");
        // 同一编码在 -Rtd 与 -Flag 中保持一致
        var airFlag = System.Text.RegularExpressions.Regex.Match(air, @"([a-z]\d{5})-Flag");
        airFlag.Success.Should().BeTrue();
        air.Should().Contain($"{airFlag.Groups[1].Value}-Rtd");

        // 地表水体环境污染源 ST=32 → Water 类 w 开头废水点位
        var water = variant.RenderCp(Now, st: "32");
        water.Should().Contain("w00000-Rtd", "ST=32 应取废水点位");
        water.Should().NotContain("a00000", "不应残留废气示例点位");
    }

    [Fact]
    public void 不带ST时RenderCp保持附录C原始示例以兼容既有行为()
    {
        var variant = CommandCpCatalog.Find("2011-upload")!;
        var cp = variant.RenderCp(Now);
        cp.Should().Contain("w19102-Rtd", "无 ST 时应保留附录 C 原始示例点位");
        cp.Should().Contain("w01001-Flag");
    }

    [Fact]
    public void PolId占位符应按ST类别取代表点位()
    {
        var variant = CommandCpCatalog.Find("1013")!; // CP=PolId={PolId}，固定字段命令
        variant.IsPointInsertionAllowed.Should().BeFalse();

        variant.RenderCp(Now, st: "31").Should().Be("PolId=a00000", "大气 ST 的 PolId 应为废气点位");
        variant.RenderCp(Now, st: "32").Should().Be("PolId=w00000", "地表水 ST 的 PolId 应为废水点位");
        variant.RenderCp(Now).Should().Be("PolId=w01018", "无 ST 时保持原默认");
    }

    [Theory]
    // 附录 B 未定义点位编码的系统（土壤/实验室/振动/放射性/电磁/温室气体/碳足迹/生态）
    [InlineData("25")] [InlineData("28")] [InlineData("35")] [InlineData("37")]
    [InlineData("38")] [InlineData("41")] [InlineData("51")] [InlineData("52")]
    [InlineData("71")] [InlineData("75")] [InlineData("79")]
    public void 附录B未定义点位的系统PolId应留空而非硬塞废水点位(string st)
    {
        var variant = CommandCpCatalog.Find("1013")!; // CP=PolId={PolId}
        MonitoringPointCatalog.ForSt(st).Should().BeEmpty($"{st} 在附录 B 无点位编码");
        variant.RenderCp(Now, st: st).Should().Be("PolId=", "无附录 B 点位编码时 PolId 留空由现场填写");
    }

    [Fact]
    public void 附录B未定义点位的系统数据上传命令不应套用废水示例点位()
    {
        var variant = CommandCpCatalog.Find("2011-upload")!;
        var cp = variant.RenderCp(Now, st: "41"); // 电磁环境污染源：附录 B 无编码

        cp.Should().NotContain("a00000", "无点位库时不应套用废气示例");
        cp.Should().Contain("w19102-Rtd", "附录 C 原始示例字段保留，由现场按实际修改");
    }

    [Fact]
    public void 固定CP命令不适配点位示例()
    {
        // 1014 获取新密钥 CP 只有 SKCreateTime，不应被点位适配逻辑改动
        CommandCpCatalog.Find("1014-up")!.RenderCp(Now, st: "31")
            .Should().Be("SKCreateTime=20261123120000000");
    }

    [Theory]
    [InlineData(1001)]
    [InlineData(1013)]
    [InlineData(1014)]
    [InlineData(2011)]
    [InlineData(2013)]
    [InlineData(2081)]
    [InlineData(2111)]
    [InlineData(3015)]
    [InlineData(3020)]
    [InlineData(9015)]
    public void 表12右列的现场机命令方向应为DeviceToUpstream(int cn)
    {
        CommandRegistry.Get(cn).Direction.Should().Be(CommandDirection.DeviceToUpstream);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(1002)]
    [InlineData(1012)]
    [InlineData(1062)]
    [InlineData(1064)]
    [InlineData(1072)]
    [InlineData(2012)]
    [InlineData(2022)]
    [InlineData(3011)]
    [InlineData(3021)]
    [InlineData(3024)]
    public void 表12左列的上位机命令方向应为UpstreamToDevice(int cn)
    {
        CommandRegistry.Get(cn).Direction.Should().Be(CommandDirection.UpstreamToDevice);
    }

    [Fact]
    public void 现场机命令集合不应混入上位机下发命令()
    {
        var codes = CommandRegistry.FieldDeviceCommands.Select(x => x.Code).ToHashSet();
        codes.Should().Contain([1001, 1013, 1014, 2011, 2081, 2111, 3015, 3020, 9015]);
        codes.Should().NotContain([1000, 1002, 1012, 1062, 1072, 2012, 2022, 3011, 3021, 3024]);

        CommandCpCatalog.FieldDeviceCommands.Should().OnlyContain(v => v.IsFieldDeviceCommand);
        CommandCpCatalog.FieldDeviceCommands.Select(v => v.Id).Should().NotContain("1014-down");
        CommandCpCatalog.Find("1014-down")!.IsFieldDeviceCommand.Should().BeFalse();
    }

    [Theory]
    [InlineData(1011, "1011-upload")]
    [InlineData(1061, "1061-upload")]
    [InlineData(1063, "1063-upload")]
    [InlineData(1014, "1014-up")]
    [InlineData(2011, "2011-upload")]
    [InlineData(3020, "3020-upload")]
    public void 同CN上下行并存时应优先返回现场机上传变体(int cn, string expectedId)
    {
        var variant = CommandCpCatalog.FirstFieldDeviceFor(cn);
        variant.Should().NotBeNull();
        variant!.Id.Should().Be(expectedId);
        variant.Direction.Should().Be(CommandDirection.DeviceToUpstream);
    }

    [Fact]
    public void 交互命令9013和9014应为双向()
    {
        CommandRegistry.Get(9013).Direction.Should().Be(CommandDirection.Bidirectional);
        CommandRegistry.Get(9014).Direction.Should().Be(CommandDirection.Bidirectional);
    }
}
