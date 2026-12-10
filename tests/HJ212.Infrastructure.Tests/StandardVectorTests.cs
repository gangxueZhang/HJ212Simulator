using System.Text;
using FluentAssertions;
using HJ212.Domain.Protocol;
using HJ212.Infrastructure.Codec;
using Xunit;

namespace HJ212.Infrastructure.Tests;

/// <summary>
/// 严格对齐 HJ 212—2025 附录 A.2 的数据段加密示例（密钥为 16 个 0x30）。
/// CRC 按附录 A.1 的原写法 (crc&gt;&gt;8)^byte 计算，与标准印刷值一致：
/// 295 字符示例=2200、234 字符示例=B541（这两个 CRC 都是标准真实值，不是占位符）。
/// </summary>
public class StandardVectorTests
{
    private const string Key = "0000000000000000"; // 16 个 '0' → 0x30×16，与标准示例密钥一致
    private const string Head = "QN=20240520210700000;ST=31;CN=2051;PW=123456;MN=010000A8900016F000169DC0;Flag=9;CP=&&";

    private const string CpFull =
        "DataTime=20240520210600;a01011-Min=1.35,a01011-Avg=1.35,a01011-Max=1.35,a01011-Flag=N;"
        + "a01012-Min=9.3,a01012-Avg=9.3,a01012-Max=9.3,a01012-Flag=N;"
        + "a01014-Min=3.20,a01014-Avg=3.211,a01014-Max=3.212,a01014-Flag=N";

    private const string CpShort =
        "DataTime=20240520210600;a01011-Min=1.35,a01011-Avg=1.35,a01011-Max=1.35,a01011-Flag=N;"
        + "a01014-Min=3.20,a01014-Avg=3.20,a01014-Max=3.20,a01014-Flag=N";

    // 标准示例 2 密文前 16 字节
    private const string CipherFirst16 =
        "{0xE4,0x3E,0x15,0x9A,0xCF,0xAB,0x24,0x2C,0xB5,0x31,0x55,0xFB,0x8B,0x92,0x81,0xA1";

    private static Packet PacketOf(string cp) => new(
        Flag.Parse("9"), new Qn("20240520210700000"), new StCode(StCode.Air),
        new CnCode(2051), new Password("123456"), new MnCode(MnCode.Sample), cp);

    [Fact]
    public void 示例1_明文数据段长度与CRC应对拍()
    {
        (Head + CpFull + "&&").Length.Should().Be(295);
        Crc16.ComputeHex(Encoding.ASCII.GetBytes(Head + CpFull + "&&")).Should().Be("2200");
        (Head + CpShort + "&&").Length.Should().Be(234);
        Crc16.ComputeHex(Encoding.ASCII.GetBytes(Head + CpShort + "&&")).Should().Be("B541");
    }

    [Fact]
    public void 示例2_预览应显示标准可读密文且长度CRC按明文()
    {
        var text = StandardFrameDisplay.ToStandardText(PacketOf(CpFull), Key);

        // 长度字段是明文长度 0295，而非 {0x..} 文本长度 1128 —— 这正是标准的做法
        text.Should().StartWith("##0295" + Head);
        text.Should().Contain(CipherFirst16);
        text.Should().EndWith("}&&2200\\r\\n");
        text.Should().NotContain("a01011-Min"); // 明文数据区已被密文替换
    }

    [Fact]
    public void 示例4_预览尾部不足16字符应保留明文()
    {
        var text = StandardFrameDisplay.ToStandardText(PacketOf(CpShort), Key);

        text.Should().StartWith("##0234");
        text.Should().Contain(CipherFirst16);
        text.Should().Contain("}g=N&&"); // 标准示例 4 尾部明文 g=N
        text.Should().EndWith("&&B541\\r\\n");
    }

    [Fact]
    public void 预览还原为线路字节后应仍是标准Hex文本密文帧()
    {
        var packet = PacketOf(CpFull);
        var preview = StandardFrameDisplay.ToStandardText(packet, Key);

        var wire = StandardFrameDisplay.FromStandardText(preview);
        var wireText = Encoding.ASCII.GetString(wire);

        // 线路帧是纯 ASCII 文本：长度字段 0295（按明文），密文区仍是标准 {0x..} 文本。
        wireText.Should().StartWith("##0295" + Head);
        wireText.Should().Contain(CipherFirst16);
        wireText.Should().EndWith("}&&2200\r\n");
        wire.Should().OnlyContain(b => b < 0x80, "标准帧全部由 ASCII 字符组成");

        // 按标准解码应还原出原始 CP 与明文 CRC。
        var decoded = new PacketCodec().Decode(wire, Key);
        decoded.Cp.Should().Be(CpFull);
        decoded.CrcHex.Should().Be("2200");
    }
}
