using FluentAssertions;
using HJ212.Domain.Commands;
using HJ212.Domain.Protocol;
using Xunit;

namespace HJ212.Domain.Tests;

public class CommandVersionCatalogTests
{
    [Theory]
    [InlineData(Flag.Version2005, new[] { 1011, 1021, 1031, 1041, 1061, 2011, 2021, 2031, 2041, 2051, 2061, 2071, 2072 })]
    [InlineData(Flag.Version2017, new[] { 1011, 1013, 1061, 1063, 2011, 2021, 2031, 2041, 2051, 2061, 2081, 3015, 3017, 3018, 3019, 3020 })]
    [InlineData(Flag.Version2025, new[] { 1001, 1011, 1013, 1014, 1061, 1063, 2011, 2013, 2021, 2031, 2041, 2051, 2052, 2061, 2062, 2081, 2111, 3015, 3018, 3019, 3020, 9015 })]
    public void 各版本UI现场机命令应与原文命令表完全一致(int version, int[] expected)
    {
        var actual = CommandCpCatalog.FieldDeviceCommandsForVersion(version)
            .Where(v => v.Cn is not (9011 or 9012 or 9013 or 9014))
            .Select(v => v.Cn).ToArray();

        actual.Should().Equal(expected);
    }

    [Theory]
    [InlineData(Flag.Version2005, false)]
    [InlineData(Flag.Version2017, false)]
    [InlineData(Flag.Version2025, true)]
    public void 心跳9015只有2025支持(int version, bool supported)
    {
        CommandVersionCatalog.SupportsFieldDevice(version, 9015).Should().Be(supported);
        CommandVersionCatalog.SupportsUpstreamToDevice(version, 9015).Should().BeFalse();
    }

    [Fact]
    public void 同CN在不同版本的方向和语义不能混用()
    {
        CommandVersionCatalog.SupportsUpstreamToDevice(Flag.Version2005, 1001).Should().BeTrue(
            "2005 的 1001 是上位机设置超限报警时间");
        CommandVersionCatalog.SupportsFieldDevice(Flag.Version2005, 1001).Should().BeFalse();
        CommandVersionCatalog.SupportsFieldDevice(Flag.Version2025, 1001).Should().BeTrue(
            "2025 的 1001 是现场机上传硬件序号");
        CommandVersionCatalog.SupportsUpstreamToDevice(Flag.Version2025, 1001).Should().BeFalse();

        CommandCpCatalog.FirstUpstreamForVersion(Flag.Version2005, 1001)!.Name.Should().Contain("超限报警");
        CommandCpCatalog.FirstFieldDeviceFor(1001, Flag.Version2025)!.Name.Should().Contain("硬件序号");
    }

    [Fact]
    public void 旧版3017只应在2017出现()
    {
        CommandVersionCatalog.SupportsFieldDevice(Flag.Version2017, 3017).Should().BeTrue();
        CommandVersionCatalog.SupportsUpstreamToDevice(Flag.Version2017, 3017).Should().BeTrue();
        CommandVersionCatalog.SupportsFieldDevice(Flag.Version2025, 3017).Should().BeFalse();
        CommandVersionCatalog.SupportsUpstreamToDevice(Flag.Version2025, 3017).Should().BeFalse();

        CommandCpCatalog.FirstFieldDeviceFor(3017, Flag.Version2017)!.RenderCpTemplateOnly(
            new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero))
            .Should().Be("PolId=w01018;CstartTime=000000;CTime=2");
    }

    [Theory]
    [InlineData(1013)]
    [InlineData(1063)]
    [InlineData(2081)]
    [InlineData(3015)]
    [InlineData(3018)]
    [InlineData(3019)]
    [InlineData(3020)]
    public void 这些2017命令在2005不应出现(int cn)
    {
        CommandVersionCatalog.SupportsFieldDevice(Flag.Version2005, cn).Should().BeFalse();
        CommandVersionCatalog.SupportsFieldDevice(Flag.Version2017, cn).Should().BeTrue();
    }
}
