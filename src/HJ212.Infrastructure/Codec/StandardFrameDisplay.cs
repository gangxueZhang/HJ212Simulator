using System.Text;
using HJ212.Domain.Protocol;

namespace HJ212.Infrastructure.Codec;

/// <summary>
/// 标准报文的"显示/线路"双向表示。
///
/// HJ 212—2025 附录 A.2（规范性附录）的加密示例中，密文数据区在线路上就以
/// {0xE4,0x3E,...} 这种 ASCII Hex 文本形态传输，长度字段与 CRC 均按加密前的明文计算
/// （明文帧标 0295/2200，密文帧仍标 0295/2200，已按原文实测确认）。
/// 因此预览文本就是标准线路文本，{0x..} 不应被还原为二进制；
/// 唯一差别是界面把包尾 \r\n 显示为字面两字符，发送/解析时反转义回真实 CRLF。
/// </summary>
public static class StandardFrameDisplay
{
    /// <summary>生成标准可读报文文本：##明文长度 + 数据段(密文用 {0x..}) + 明文CRC + 字面 \r\n。</summary>
    public static string ToStandardText(Packet packet, string? key)
        => FrameTextFormatter.ToDisplayText(Encode(packet, key));

    /// <summary>把预览文本还原为线路字节：仅反转义字面 \r\n，{0x..} 保持为 ASCII Hex 文本。</summary>
    public static byte[] FromStandardText(string text)
        => FrameTextFormatter.FromDisplayText(text);

    private static byte[] Encode(Packet packet, string? key)
    {
        var keyBytes = string.IsNullOrEmpty(key) ? [] : Encoding.ASCII.GetBytes(key);
        return new PacketCodec().Encode(packet, keyBytes.Length == 0 ? null : key);
    }
}
