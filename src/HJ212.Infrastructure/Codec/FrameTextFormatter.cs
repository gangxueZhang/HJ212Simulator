using System.Text;

namespace HJ212.Infrastructure.Codec;

/// <summary>
/// 线路帧字节与可打印显示文本之间的无损转换。
/// 用于报文预览：二进制密文不能直接用 ASCII 解码（会变成 '?' 乱码），
/// 统一把可打印字符原样显示、CR/LF 转义为 \r/\n、其余字节显示为 {HH}。
/// </summary>
public static class FrameTextFormatter
{
    /// <summary>把线路字节转成可打印文本。</summary>
    public static string ToDisplayText(ReadOnlySpan<byte> frame)
    {
        var sb = new StringBuilder(frame.Length + 16);
        foreach (var b in frame)
        {
            if (b == 0x0D) sb.Append("\\r");
            else if (b == 0x0A) sb.Append("\\n");
            else if (b is >= 0x20 and <= 0x7E) sb.Append((char)b);
            else sb.Append('{').Append(b.ToString("X2")).Append('}');
        }
        return sb.ToString();
    }

    /// <summary>ToDisplayText 的逆过程，把显示文本无损还原为线路字节。</summary>
    public static byte[] FromDisplayText(string text)
    {
        var result = new List<byte>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                var next = text[i + 1];
                if (next == 'r') { result.Add(0x0D); i++; continue; }
                if (next == 'n') { result.Add(0x0A); i++; continue; }
                if (next == '\\') { result.Add((byte)'\\'); i++; continue; }
            }
            if (c == '{' && i + 3 < text.Length && text[i + 3] == '}'
                && Uri.IsHexDigit(text[i + 1]) && Uri.IsHexDigit(text[i + 2]))
            {
                result.Add(Convert.ToByte(text.Substring(i + 1, 2), 16));
                i += 3;
                continue;
            }
            result.Add(c <= 0x7F ? (byte)c : (byte)'?');
        }
        return [.. result];
    }
}
