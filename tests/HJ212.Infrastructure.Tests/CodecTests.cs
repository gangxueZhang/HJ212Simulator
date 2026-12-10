using System.Text;
using FluentAssertions;
using HJ212.Domain.Protocol;
using HJ212.Infrastructure.Codec;
using Xunit;

namespace HJ212.Infrastructure.Tests;

public class CodecTests
{
    private const string Key = "0000000000000000";

    private static Packet Sample() => new(
        Flag.Create(needReply: true), new Qn("20240520210700000"), new StCode(StCode.Air),
        new CnCode(2051), new Password("123456"), new MnCode(MnCode.Sample),
        "DataTime=20240520210600;a01011-Min=1.35,a01011-Avg=1.35,a01011-Max=1.35,a01011-Flag=N");

    [Fact]
    public void EncodeDecode_加密帧应为标准Hex文本且长度CRC按明文()
    {
        var codec = new PacketCodec();
        var packet = Sample();
        var frame = codec.Encode(packet, Key);
        var text = Encoding.ASCII.GetString(frame);

        // 标准附录 A.2：密文数据区为 {0x..} Hex 文本，长度/CRC 仍按明文数据段。
        text[2..6].Should().Be(packet.BuildPlainDataSegment().Length.ToString("D4"));
        text.Should().Contain("{0x");
        text.Should().NotContain("a01011-Min");
        text.Should().EndWith(packet.CrcHex + "\r\n");
        // 密文 Hex 化后帧长 > 明文长度 + 12，证明确实文本化且长度字段没跟着变。
        frame.Length.Should().BeGreaterThan(6 + packet.BuildPlainDataSegment().Length + 4 + 2);

        var parsed = codec.Decode(frame, Key);
        parsed.Cp.Should().Be(packet.Cp);
        parsed.CrcHex.Should().Be(packet.CrcHex);
    }

    [Fact]
    public void EncodeDecode_明文帧应原样往返()
    {
        var codec = new PacketCodec();
        var packet = Sample();
        var frame = codec.Encode(packet); // 不带密钥 → 明文
        var text = Encoding.ASCII.GetString(frame);

        text.Should().Contain("CP=&&DataTime=");
        text.Should().NotContain("{0x");
        frame.Length.Should().Be(6 + packet.BuildPlainDataSegment().Length + 4 + 2);
        codec.Decode(frame).Cp.Should().Be(packet.Cp);
    }

    [Fact]
    public void Decode_现场反馈2051密文帧_长度与CRC应有效且可按184字节分段接收()
    {
        const string key = "0000000000000000";
        const string text = "##0172QN=20261207090556434;ST=31;CN=2051;PW=123456;MN=010000A8900016F000169DC0;Flag=9;CP=&&{0x0A,0x0E,0x67,0xBA,0xAE,0xD5,0x0D,0xC2,0xAC,0x99,0x01,0xCC,0xA9,0x93,0x01,0xFB,0xCC,0x77,0x2A,0x17,0x1A,0x88,0xEF,0x1E,0x43,0x7B,0x05,0xFA,0x5B,0x30,0x20,0x07,0xB3,0x6A,0x2F,0x08,0x92,0xB2,0xC2,0xE8,0xB2,0x46,0x90,0x49,0xEA,0xDC,0x27,0xF6,0x32,0x83,0x60,0x91,0xDE,0x35,0xC3,0x90,0x56,0xF4,0x23,0x43,0xF6,0x9D,0x7B,0x11,0xDF,0x6E,0x20,0xC8,0xDA,0x84,0xCF,0x13,0x83,0x94,0x12,0x93,0xF4,0xF0,0xA7,0xB1}lag=N&&CAC1\r\n";
        var frame = Encoding.ASCII.GetBytes(text);
        var codec = new PacketCodec();

        var packet = codec.Decode(frame, key);

        packet.Cn.Value.Should().Be(2051);
        packet.BuildPlainDataSegment().Length.Should().Be(172);
        packet.CrcHex.Should().Be("CAC1");
        frame.Length.Should().Be(505);

        // 现场采集端恰好只展示了 184 字节：6 + 0172 + 4 + 2。
        // 这只是 TCP 的第一段，不代表完整帧；分帧器必须等剩余字节和 CRLF 到达后再交付。
        var framer = new StreamPacketFramer();
        framer.Push(frame.AsSpan(0, 184)).Should().BeEmpty();
        framer.Push(frame.AsSpan(184)).Should().ContainSingle().Which.Should().Equal(frame);
    }

    [Fact]
    public void FaultInjector_CRC错误应改变最后一位()
    {
        var codec = new PacketCodec();
        var frame = codec.Encode(Sample(), Key, new FaultInjectionOptions(FaultKind.CrcError));
        var text = Encoding.ASCII.GetString(frame);
        text[^3..^2].Should().NotBe(Sample().CrcHex[^1..]);
    }
}

public class FramerTests
{
    [Fact]
    public void Push_长度字段小于实际数据段的标准密文帧应按CRLF正确切出()
    {
        var framer = new StreamPacketFramer();
        // 模拟标准密文帧：长度字段写明文 0008，数据段却是更长的 {0x..} Hex 文本（纯 ASCII、无 CRLF）。
        var segment = "QN=...;CP=&&{0x41,0x42,0x43,0x44}&&";
        byte[] frame = [.. Encoding.ASCII.GetBytes("##0008" + segment + "2200\r\n")];

        var results = framer.Push(frame.AsSpan(0, 5))
            .Concat(framer.Push(frame.AsSpan(5, 10)))
            .Concat(framer.Push(frame.AsSpan(15)))
            .ToList();

        results.Should().ContainSingle();
        results[0].Should().BeEquivalentTo(frame);
    }
}
