using System.Text;
using HJ212.Application.Ports;
using HJ212.Domain.Protocol;
using HJ212.Infrastructure.Crypto;

namespace HJ212.Infrastructure.Codec;

/// <summary>
/// 编解码适配器：按 CN/版本决定是否加密，并在编码后执行报文级故障注入。
/// 线路帧遵循 HJ 212—2025 附录 A.2：加密数据区为 {0xNN,...} Hex 文本，长度/CRC 按明文。
/// </summary>
public sealed class PacketCodec : IPacketCodec
{
    private readonly ICipher _cipher = new Sm4Cipher();

    public byte[] Encode(Packet packet, string? key = null, FaultInjectionOptions? faults = null)
    {
        var keyBytes = string.IsNullOrEmpty(key) ? [] : Encoding.ASCII.GetBytes(key);
        var applyFaults = faults;

        // 字段错误必须在序列化「之前」改 Packet 字段值：数据段一变，长度、CRC、密文都要跟着重算。
        // 若只在线路帧上改字节，加密帧的 CRC 是按明文数据段算的，注入器无法还原明文，
        // 对端必然先判 CRC 失败直接丢帧，字段错误就退化成了 CRC 错误。
        // 在 Packet 层改则一切自然一致，采集器能真正解析到「错误的字段值」。
        if (faults is { Kind: FaultKind.FieldError } f && FaultInjector.ShouldInject(f))
        {
            var mutated = MutateField(packet, f.FieldName);
            if (mutated is not null)
            {
                packet = mutated;
                applyFaults = f with { Kind = FaultKind.None }; // 已注入，避免 Apply 二次概率抽样
            }
        }

        var frame = packet.Serialize(_cipher, keyBytes);
        return FaultInjector.Apply(frame, applyFaults);
    }

    /// <summary>构造字段值被扰动的新 Packet；仅支持可安全重建的协议头字段。</summary>
    private static Packet? MutateField(Packet p, string field)
    {
        static string Flip(string s) => s.Length == 0 ? s : (s[0] == 'A' ? "B" : "A") + s[1..];
        return field.ToUpperInvariant() switch
        {
            "MN" => new Packet(p.Flag, p.Qn, p.St, p.Cn, p.Password,
                new MnCode(Flip(p.Mn.Value)), p.Cp, fragment: p.Fragment, isReupload: p.IsReupload),
            "PW" => new Packet(p.Flag, p.Qn, p.St, p.Cn,
                new Password(Flip(p.Password.Value)), p.Mn, p.Cp, fragment: p.Fragment, isReupload: p.IsReupload),
            _ => null // 其它字段回退给 FaultInjector 的字节级处理（内部会重算 CRC）
        };
    }

    public Packet Decode(ReadOnlyMemory<byte> frame, string? key = null)
    {
        var keyBytes = string.IsNullOrEmpty(key) ? [] : Encoding.ASCII.GetBytes(key);
        if (keyBytes.Length > 0)
        {
            try { return Packet.Decode(frame, _cipher, keyBytes); }
            catch (CrcMismatchException)
            {
                // 部分采集器对下行请求命令不加密，按标准 CN 解密失败时退回明文解析。
            }
        }
        return Packet.Decode(frame);
    }
}
