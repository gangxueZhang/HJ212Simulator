namespace HJ212.Domain.Protocol;

/// <summary>
/// HJ 212—2025 附录 A.1 的 ANSI CRC16：初值 FFFF，多项式 A001（反射），结果高字节在前。
/// 关键：每一步先用「校验寄存器右移 8 位」与当前字节异或（crc = (crc &gt;&gt; 8) ^ byte），
/// 而不是常见的 Modbus 写法 crc ^= byte。两者结果不同；标准附录的三个示例
/// （87 字符→2200、295 字符→2200、234 字符→B541）只能用前者复现。
/// </summary>
public static class Crc16
{
    public static ushort Compute(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            // 标准附录 A.1 原文：crc_reg = (crc_reg >> 8) ^ puchMsg[i];
            crc = (ushort)((crc >> 8) ^ b);
            for (var i = 0; i < 8; i++)
            {
                var check = (crc & 0x0001) != 0;
                crc >>= 1;
                if (check) crc ^= 0xA001;
            }
        }
        return crc;
    }

    /// <summary>返回 4 位大写十六进制，高位在前（与标准报文中的 CRC 字段顺序一致）。</summary>
    public static string ComputeHex(ReadOnlySpan<byte> data) => Compute(data).ToString("X4");

    public static bool Verify(ReadOnlySpan<byte> data, string expectedHex) =>
        string.Equals(ComputeHex(data), expectedHex, StringComparison.OrdinalIgnoreCase);
}
