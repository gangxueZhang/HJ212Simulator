using FluentAssertions;
using HJ212.Domain.Protocol;
using Xunit;

namespace HJ212.Domain.Tests;

public class ProtocolVersionTests
{
    [Fact]
    public void Flag版本位_应与标准定义一致()
    {
        Flag.Create(version: 0, needReply: true).Value.Should().Be(0b00000001); // 2005 + D
        Flag.Create(version: 1, needReply: true).Value.Should().Be(0b00000101); // 2017 + D
        Flag.Create(version: 2, needReply: true).Value.Should().Be(0b00001001); // 2025 + D = 9
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void 只有2025版支持加密(int version, bool supported)
    {
        Flag.Versions.SupportsEncryption(version).Should().Be(supported);
        Flag.Create(version: version).Is2025.Should().Be(supported);
    }

    [Theory]
    [InlineData("HJ/T 212—2005", 0)]
    [InlineData("HJ 212—2017", 1)]
    [InlineData("HJ 212—2025", 2)]
    public void 版本名称应正确映射(string name, int version)
    {
        Flag.Versions.FromName(name).Should().Be(version);
        Flag.Versions.NameOf(version).Should().Be(name);
    }
}
