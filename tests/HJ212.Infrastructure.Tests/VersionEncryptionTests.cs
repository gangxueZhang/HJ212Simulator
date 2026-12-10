using System.Text;
using FluentAssertions;
using HJ212.Domain.Protocol;
using HJ212.Infrastructure.Codec;
using HJ212.Infrastructure.Crypto;
using Xunit;

namespace HJ212.Infrastructure.Tests;

/// <summary>验证"版本决定加密"这一核心规则：2005/2017 版即使配了密钥也必须走明文。</summary>
public class VersionEncryptionTests
{
    private const string Key = "0000000000000000";

    private static Packet BuildPacket(int version) => new(
        flag: Flag.Create(version: version, needReply: true),
        qn: new Qn("20240520210700000"),
        st: new StCode(StCode.Water),
        cn: new CnCode(2011),
        password: new Password("123456"),
        mn: new MnCode(MnCode.Sample),
        cp: "DataTime=20240520210600;a01011-Avg=1.35,a01011-Flag=N");

    [Theory]
    [InlineData(Flag.Version2005)]
    [InlineData(Flag.Version2017)]
    public void 老版本_即使传入密钥也必须以明文发送(int version)
    {
        var packet = BuildPacket(version);
        var codec = new PacketCodec();

        var frame = codec.Encode(packet, Key);
        var text = Encoding.ASCII.GetString(frame);

        text.Should().Contain("CP=&&DataTime=20240520210600");
        text.Should().NotContain("{0x");
        codec.Decode(frame, Key).Cp.Should().Be(packet.Cp);
    }

    [Fact]
    public void 版本2025_数据命令应以密文发送且可解密()
    {
        var packet = BuildPacket(Flag.Version2025);
        var codec = new PacketCodec();

        var frame = codec.Encode(packet, Key);
        var text = Encoding.ASCII.GetString(frame);

        text.Should().NotContain("DataTime=20240520210600");
        codec.Decode(frame, Key).Cp.Should().Be(packet.Cp);

        // 不带密钥按明文解密应失败（CRC 对不上），证明确实加密了。
        var act = () => codec.Decode(frame);
        act.Should().Throw<Exception>();
    }

    [Theory]
    [InlineData(Flag.Version2005, "Flag=1")]
    [InlineData(Flag.Version2017, "Flag=5")]
    public void 标准显示_老版本不出现花括号密文(int version, string flagText)
    {
        var packet = BuildPacket(version);
        var text = StandardFrameDisplay.ToStandardText(packet, Key);

        text.Should().Contain(flagText);
        text.Should().Contain("DataTime=20240520210600");
        text.Should().NotContain("{0x");
    }

    [Fact]
    public void 标准显示_2025版密文首组与标准附录一致()
    {
        var packet = BuildPacket(Flag.Version2025);
        var text = StandardFrameDisplay.ToStandardText(packet, Key);

        text.Should().Contain("{0xE4,0x3E,0x15,0x9A,0xCF,0xAB,0x24,0x2C,0xB5,0x31,0x55,0xFB,0x8B,0x92,0x81,0xA1,");
    }
}
