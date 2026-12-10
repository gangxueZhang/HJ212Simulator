using FluentAssertions;
using HJ212.Domain.Simulation;
using Xunit;

namespace HJ212.Domain.Tests;

public class MonitoringPointCatalogTests
{
    [Fact]
    public void 附录B点位库_应包含各类常用监测参数()
    {
        MonitoringPointCatalog.All.Should().NotBeEmpty();
        MonitoringPointCatalog.All.Should().Contain(p => p.Code == "w01018" && p.Name == "化学需氧量");
        MonitoringPointCatalog.All.Should().Contain(p => p.Code == "a21026" && p.Name == "二氧化硫");
        MonitoringPointCatalog.All.Should().Contain(p => p.Code == "LA");
        MonitoringPointCatalog.All.Should().Contain(p => p.Code == "d101xx" && p.Category == MonitoringPointCategory.Power);
        FieldInfoCatalog.All.Should().Contain(i => i.Code == "i12001" && i.Name == "工作状态");
    }

    [Theory]
    [InlineData("32", "w01018", true)]
    [InlineData("32", "a21026", false)]
    [InlineData("31", "a21026", true)]
    [InlineData("44", "d101xx", true)]
    [InlineData("45", "p101xx", true)]
    [InlineData("23", "LA", true)]
    [InlineData("91", "w01018", false)]
    public void 点位应按当前ST过滤(string st, string code, bool expected)
    {
        MonitoringPointCatalog.ForSt(st).Any(p => p.Code == code).Should().Be(expected);
    }

    [Fact]
    public void 系统编码目录_应覆盖表7常用系统()
    {
        StCatalog.All.Should().Contain(s => s.Code == "31" && s.Name == "大气环境污染源");
        StCatalog.All.Should().Contain(s => s.Code == "44" && s.Name == "设施用电监控");
        StCatalog.DisplayName("45").Should().Be("关键生产工况监控");
    }
}
