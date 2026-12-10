using FluentAssertions;
using HJ212.Domain.Protocol;
using HJ212.Domain.Simulation;
using Xunit;

namespace HJ212.Domain.Tests;

public class ValueGeneratorTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly Factor[] Factors =
    [
        new Factor("a01011", "二氧化硫", new DataType("N5.1"), new ValueProfile(1.35, 0, 0, 300))
    ];

    private static Station MakeStation() => new("测试现场机", "010000A8900016F000169DC0", "123456",
        StCode.Air, Factors);

    [Fact]
    public void 实时数据应使用Rtd字段_符合标准表5与附录C()
    {
        var cp = ValueGenerator.BuildCp(MakeStation(), Now);
        cp.Should().Contain("a01011-Rtd=");
        cp.Should().Contain("a01011-Flag=N");
        cp.Should().NotContain("a01011-Avg=");
    }

    [Fact]
    public void 历史数据应包含Cou与MinAvgMax_符合附录C()
    {
        var cp = ValueGenerator.BuildCp(MakeStation(), Now, includeMinMax: true, cumulativeMinutes: 60);
        cp.Should().Contain("a01011-Cou=");
        cp.Should().Contain("a01011-Min=");
        cp.Should().Contain("a01011-Avg=");
        cp.Should().Contain("a01011-Max=");
        cp.Should().NotContain("a01011-Rtd=");
    }

    [Fact]
    public void 原始监测数据应带SampleTime()
    {
        var cp = ValueGenerator.BuildCp(MakeStation(), Now, includeMinMax: true,
            includeSampleTime: true, cumulativeMinutes: 60);
        cp.Should().Contain("a01011-SampleTime=20261123110000");
    }

    [Theory]
    [InlineData("N5.1", 5, 1)]
    [InlineData("N10.2", 10, 2)]
    [InlineData("N1", 1, 0)]
    [InlineData("S4", 4, 0)]
    public void 数据类型应正确解析整数位与小数位(string text, int integerDigits, int decimalDigits)
    {
        var type = new DataType(text);
        type.IntegerDigits.Should().Be(integerDigits);
        type.DecimalDigits.Should().Be(decimalDigits);
    }
}
