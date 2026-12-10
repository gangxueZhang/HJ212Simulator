using FluentAssertions;
using HJ212.Domain.Protocol;
using Xunit;

namespace HJ212.Domain.Tests;

public class FlagTests
{
    [Theory]
    [InlineData(false, false, 8)]
    [InlineData(true, false, 9)]
    [InlineData(false, true, 10)]
    [InlineData(true, true, 11)]
    public void Create_应按位定义生成标准Flag(bool needReply, bool fragment, int expected)
    {
        var flag = Flag.Create(Flag.Version2025, fragment, needReply);
        flag.Value.Should().Be((byte)expected);
        flag.Version.Should().Be(2);
        flag.Is2025.Should().BeTrue();
        flag.NeedReply.Should().Be(needReply);
        flag.HasFragment.Should().Be(fragment);
    }

    [Theory]
    [InlineData("8", 8)]
    [InlineData("9", 9)]
    [InlineData("10", 10)]
    [InlineData("11", 11)]
    public void Parse_应解析常用值(string text, int expected)
    {
        Flag.Parse(text).Value.Should().Be((byte)expected);
    }

    [Fact]
    public void Parse_非法值应抛异常()
    {
        var act = () => Flag.Parse("64");
        act.Should().Throw<FormatException>();
    }
}
