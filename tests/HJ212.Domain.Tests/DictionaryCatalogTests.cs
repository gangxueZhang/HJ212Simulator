using FluentAssertions;
using HJ212.Domain.Simulation;
using Xunit;

namespace HJ212.Domain.Tests;

public class DictionaryCatalogTests
{
    [Fact]
    public void 字典应覆盖各类编码表且数量完整()
    {
        DictionaryCatalog.Parameters.Should().NotBeEmpty();
        DictionaryCatalog.Parameters.Should().HaveCountGreaterThan(350);
        DictionaryCatalog.InfoFields.Should().HaveCountGreaterThan(150);
        DictionaryCatalog.Fields.Should().NotBeEmpty();
        DictionaryCatalog.Commands.Should().NotBeEmpty();
        DictionaryCatalog.UploadRequirements.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("w01018", "化学需氧量")]
    [InlineData("a21026", "二氧化硫")]
    [InlineData("d101xx", "设施总线 A 相电流")]
    [InlineData("p101xx", "锅炉/燃气轮机工况标记")]
    public void 参数编码应含中文名称(string code, string name)
    {
        DictionaryCatalog.Parameters.Should().Contain(p => p.Code == code && p.Name.Contains(name));
    }

    [Fact]
    public void 现场端信息编码应覆盖常用字段()
    {
        DictionaryCatalog.InfoFields.Should().Contain(i => i.Code == "i11001");
        DictionaryCatalog.InfoFields.Should().Contain(i => i.Code == "i12001" && i.Name == "工作状态");
        DictionaryCatalog.InfoFields.Should().Contain(i => i.Code == "i72001");
    }

    [Theory]
    [InlineData("32", "w01018", true)]   // 地表水污染源 → 水参数
    [InlineData("32", "a21026", false)]
    [InlineData("31", "a21026", true)]   // 大气污染源 → 气参数
    [InlineData("44", "d101xx", true)]   // 设施用电
    [InlineData("45", "p101xx", true)]   // 关键生产工况
    [InlineData("43", "e101xx", true)]   // 废水工况
    [InlineData("91", "w01018", false)]  // 系统交互无参数
    public void 参数应按ST过滤(string st, string code, bool expected)
    {
        DictionaryCatalog.ParametersBySt(st).Any(p => p.Code == code).Should().Be(expected);
    }

    [Fact]
    public void 字段对照表应含关键字段()
    {
        DictionaryCatalog.Fields.Should().Contain(f => f.Field == "SystemTime");
        DictionaryCatalog.Fields.Should().Contain(f => f.Field.Contains("Rtd"));
    }

    private static bool HasCode(CommandEntry entry, string code)
        => entry.Codes.Split(',').Any(c => c == code);

    [Fact]
    public void 命令编码表应含常用命令()
    {
        DictionaryCatalog.Commands.Should().Contain(c => HasCode(c, "2011"));
        DictionaryCatalog.Commands.Should().Contain(c => HasCode(c, "1001"));
    }

    [Fact]
    public void 三版字典应使用各自原表数据()
    {
        var v2005 = DictionaryCatalogs.ForVersion(Protocol.Flag.Version2005);
        v2005.Parameters.Should().HaveCount(93);
        v2005.Fields.Should().HaveCount(41);
        v2005.Commands.Should().HaveCount(45);
        v2005.InfoFields.Should().BeEmpty();
        v2005.UploadRequirements.Should().BeEmpty();

        var v2017 = DictionaryCatalogs.ForVersion(Protocol.Flag.Version2017);
        v2017.Parameters.Should().HaveCount(341);
        v2017.InfoFields.Should().HaveCount(38);
        v2017.Fields.Should().HaveCount(37);
        v2017.Commands.Should().HaveCount(52);
        v2017.UploadRequirements.Should().BeEmpty();

        var v2025 = DictionaryCatalogs.ForVersion(Protocol.Flag.Version2025);
        v2025.Parameters.Should().HaveCount(DictionaryCatalog.Parameters.Count + 13);
        v2025.UploadRequirements.Should().NotBeEmpty();
    }

    [Fact]
    public void 旧版命令表不应把预留9015显示为2025心跳()
    {
        DictionaryCatalogs.ForVersion(0).Commands.Should().NotContain(c => c.Name == "心跳包");
        var v2017 = DictionaryCatalogs.ForVersion(1).Commands;
        v2017.Should().NotContain(c => c.Name == "心跳包");
        v2017.Should().Contain(c => c.Codes == "9015-9999" && c.CommandType == "预留命令");
        DictionaryCatalogs.ForVersion(2).Commands.Should().Contain(c => HasCode(c, "9015") && c.Name == "心跳包");
    }

    [Fact]
    public void 同一命令编码应显示当前版本原始语义()
    {
        DictionaryCatalogs.ForVersion(0).Commands.Should()
            .Contain(c => c.Codes == "1001" && c.Name == "设置超限报警时间");
        DictionaryCatalogs.ForVersion(2).Commands.Should()
            .Contain(c => HasCode(c, "1001") && c.Name == "上传数采仪硬件序号");
    }

    [Fact]
    public void 旧版参数与现场端信息应来自对应标准()
    {
        DictionaryCatalogs.ForVersion(0).Parameters.Should()
            .Contain(p => p.Code == "011" && p.Name.Contains("化学需氧量") && p.Category == "水");
        DictionaryCatalogs.ForVersion(1).InfoFields.Should()
            .Contain(p => p.Code == "i12002" && p.Name == "分析仪与数采仪通讯状态");
        DictionaryCatalogs.ForVersion(2).InfoFields.Should()
            .Contain(p => p.Code == "i12002" && p.Name == "分析仪和控制系统报警");
    }

    [Theory]
    [InlineData(0, "32", "011", true)]
    [InlineData(0, "31", "02", true)]
    [InlineData(0, "23", "L10", true)]
    [InlineData(1, "51", "g101xx", true)]
    [InlineData(1, "52", "e101xx", true)]
    [InlineData(1, "23", "LA", true)]
    [InlineData(2, "23", "LBg", true)]
    [InlineData(2, "44", "d101xx", true)]
    [InlineData(0, "44", "d101xx", false)]
    public void 参数应按版本和ST共同过滤(int version, string st, string code, bool expected)
    {
        DictionaryCatalogs.ForVersion(version).ParametersBySt(st)
            .Any(p => p.Code == code).Should().Be(expected);
    }
}
