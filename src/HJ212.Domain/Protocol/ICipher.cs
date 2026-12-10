namespace HJ212.Domain.Protocol;

/// <summary>
/// 对称加密端口，领域层只定义契约，实现在基础设施层。
/// 密文的线路表示由 Packet 负责：HJ 212—2025 附录 A.2 规定加密数据区在线路上
/// 以标准 {0xNN,0xNN,...} Hex 文本形态传输，长度字段与 CRC 均按明文计算。
/// </summary>
public interface ICipher
{
    byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> key);

    byte[] Decrypt(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> key);
}
