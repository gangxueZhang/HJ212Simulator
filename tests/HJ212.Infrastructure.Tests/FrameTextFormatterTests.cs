using System.Text;
using FluentAssertions;
using HJ212.Infrastructure.Codec;
using Xunit;

namespace HJ212.Infrastructure.Tests;

public class FrameTextFormatterTests
{
    [Fact]
    public void ToDisplayText_二进制密文不应出现问号乱码()
    {
        // 全部是不可打印字节，ASCII.GetString 会把它们变成 '?'
        var frame = new byte[] { (byte)'#', (byte)'#', 0x00, 0xE4, 0x01, 0xFF, 0x0D, 0x0A };

        var text = FrameTextFormatter.ToDisplayText(frame);

        text.Should().NotContain("?");
        text.Should().Be("##{00}{E4}{01}{FF}\\r\\n");
    }

    [Fact]
    public void RoundTrip_任意字节显示后再还原应完全一致()
    {
        var frame = new byte[256];
        for (var i = 0; i < 256; i++) frame[i] = (byte)i;

        var restored = FrameTextFormatter.FromDisplayText(FrameTextFormatter.ToDisplayText(frame));

        restored.Should().Equal(frame);
    }

    [Fact]
    public void RoundTrip_Hex文本密文与反斜杠应原样保留()
    {
        const string text = "##0198QN=...;CP=&&{0x11,0x2A,0xFF}tail&&C6C5\\r\\n";

        var restored = FrameTextFormatter.FromDisplayText(text);

        Encoding.ASCII.GetString(restored).Should().Be(text.Replace("\\r", "\r").Replace("\\n", "\n"));
    }
}
