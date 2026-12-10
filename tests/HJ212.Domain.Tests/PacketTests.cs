using System.Text;
using FluentAssertions;
using HJ212.Domain.Protocol;
using Xunit;

namespace HJ212.Domain.Tests;

public class PacketTests
{
    private static Packet Sample() => new(
        Flag.Create(needReply: true),
        new Qn("20240520210700000"),
        new StCode(StCode.Air),
        new CnCode(2051),
        new Password("123456"),
        new MnCode(MnCode.Sample),
        "DataTime=20240520210600;a01011-Avg=1.35,a01011-Flag=N");

    [Fact]
    public void QnNow_应生成17位时间戳_标准表3()
    {
        // 标准表 3：QN=YYYYMMDDhhmmsszzz，值为 17 位（字段完整长度 20 含 "QN="）。
        Qn.Now().Value.Should().HaveLength(17);
        Qn.Now(sequence: 5).Value.Should().HaveLength(17);
        Qn.Now().Value.Should().MatchRegex("^\\d{17}$");
    }

    [Fact]
    public void QnParse_14或17位均可_老报文自动补毫秒()
    {
        Qn.Parse("20261123120000").Value.Should().Be("20261123120000000");
        Qn.Parse("20261123120000001").Value.Should().Be("20261123120000001");
    }

    [Fact]
    public void Serialize_应使用明文长度与明文CRC()
    {
        var frame = Encoding.ASCII.GetString(Sample().Serialize());
        frame.Should().StartWith("##");
        frame[2..6].Should().Be("0140");
        frame.Should().EndWith("\r\n");
        var crc = Crc16.ComputeHex(Encoding.ASCII.GetBytes(frame[6..^6]));
        frame[^6..^2].Should().Be(crc);
    }

    [Fact]
    public void Decode_明文字节流应可往返()
    {
        var original = Sample();
        var frame = original.Serialize();
        var parsed = Packet.Decode(frame);

        parsed.Qn.Value.Should().Be(original.Qn.Value);
        parsed.St.Value.Should().Be(StCode.Air);
        parsed.Cn.Value.Should().Be(2051);
        parsed.Flag.Should().Be(original.Flag);
        parsed.Cp.Should().Be(original.Cp);
        parsed.CrcHex.Should().Be(original.CrcHex);
    }

    [Fact]
    public void Decode_分包字段应解析()
    {
        var packet = new Packet(
            Flag.Create(needReply: true, hasFragment: true),
            new Qn("20240520210700000"), new StCode(StCode.Water), new CnCode(2051),
            new Password("123456"), new MnCode(MnCode.Sample),
            "DataTime=20240520210600;w01018-Avg=12.3,w01018-Flag=N",
            fragment: new PnumPno(3, 2));

        var frame = packet.Serialize();
        Encoding.ASCII.GetString(frame).Should().Contain(";PNUM=3;PNO=2;");
        var parsed = Packet.Decode(frame);
        parsed.Fragment.Should().Be(new PnumPno(3, 2));
    }

    [Fact]
    public void Decode_CRC错误应抛异常()
    {
        var frame = Sample().Serialize();
        frame[8] = frame[8] == (byte)'1' ? (byte)'2' : (byte)'1'; // 篡改数据段内容
        var act = () => Packet.Decode(frame);
        act.Should().Throw<CrcMismatchException>();
    }

    [Fact]
    public void RequiresEncryption_2025版应覆盖数据命令与1014及3020()
    {
        var v = Flag.Version2025;
        Packet.RequiresEncryption(new CnCode(2011), v).Should().BeTrue();
        Packet.RequiresEncryption(new CnCode(2999), v).Should().BeTrue();
        Packet.RequiresEncryption(new CnCode(1014), v).Should().BeTrue();
        Packet.RequiresEncryption(new CnCode(3020), v).Should().BeTrue();
        Packet.RequiresEncryption(new CnCode(9011), v).Should().BeFalse();
        Packet.RequiresEncryption(new CnCode(1000), v).Should().BeFalse();
    }

    [Theory]
    [InlineData(Flag.Version2005)]
    [InlineData(Flag.Version2017)]
    public void RequiresEncryption_老版本一律不加密(int version)
    {
        Packet.RequiresEncryption(new CnCode(2011), version).Should().BeFalse();
        Packet.RequiresEncryption(new CnCode(2051), version).Should().BeFalse();
        Packet.RequiresEncryption(new CnCode(1014), version).Should().BeFalse();
        Packet.RequiresEncryption(new CnCode(3020), version).Should().BeFalse();
    }
}
