using HJ212.Domain.Protocol;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;

namespace HJ212.Infrastructure.Crypto;

/// <summary>SM4-ECB/NoPadding，纯托管实现，三平台可用。</summary>
/// <remarks>密文的线路表示（{0x..} Hex 文本）由 Packet 负责，本类只做分组加解密。</remarks>
public sealed class Sm4Cipher : ICipher
{
    public byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> key) => Process(plaintext, key, forEncryption: true);

    public byte[] Decrypt(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> key) => Process(ciphertext, key, forEncryption: false);

    private static byte[] Process(ReadOnlySpan<byte> input, ReadOnlySpan<byte> key, bool forEncryption)
    {
        if (key.Length != 16) throw new ArgumentException("SM4 密钥必须为 16 字节", nameof(key));
        if (input.Length % 16 != 0) throw new ArgumentException("SM4 分组长度必须为 16 的整数倍", nameof(input));

        var engine = new SM4Engine();
        engine.Init(forEncryption, new KeyParameter(key.ToArray()));
        var output = new byte[input.Length];
        var block = new byte[16];
        for (var offset = 0; offset < input.Length; offset += 16)
        {
            input.Slice(offset, 16).CopyTo(block);
            engine.ProcessBlock(block, 0, block, 0);
            block.CopyTo(output, offset);
        }
        return output;
    }
}
