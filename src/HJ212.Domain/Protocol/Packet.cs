using System.Text;

namespace HJ212.Domain.Protocol;

/// <summary>
/// HJ 212 报文聚合根。
/// 关键顺序（标准附录 A.2）：先按明文数据段计算 CRC 并确定长度，再对 CP 数据区加密；
/// 解密时先还原明文数据段，再用明文校验 CRC。
/// </summary>
public sealed class Packet
{
    public Flag Flag { get; }
    public Qn Qn { get; }
    public StCode St { get; }
    public CnCode Cn { get; }
    public Password Password { get; }
    public MnCode Mn { get; }
    public PnumPno? Fragment { get; }
    public bool IsReupload { get; }

    /// <summary>CP 数据区明文（不含 "CP=&&" 与结尾 "&&"）。</summary>
    public string Cp { get; }

    /// <summary>明文数据段的 CRC，4 位大写十六进制。</summary>
    public string CrcHex { get; }

    public Packet(
        Flag flag,
        Qn qn,
        StCode st,
        CnCode cn,
        Password password,
        MnCode mn,
        string cp,
        string? crcHex = null,
        PnumPno? fragment = null,
        bool isReupload = false)
    {
        Flag = flag;
        Qn = qn;
        St = st;
        Cn = cn;
        Password = password;
        Mn = mn;
        Cp = cp ?? string.Empty;
        Fragment = fragment;
        IsReupload = isReupload;
        CrcHex = crcHex ?? Crc16.ComputeHex(Encoding.ASCII.GetBytes(BuildPlainDataSegment()));
    }

    /// <summary>
    /// 命令本身属于加密范围。注意：是否真正加密还要看报文版本——SM4 是 2025 版新增要求，
    /// 2005/2017 版即使命令码落在 2000~2999 也必须明文传输。
    /// </summary>
    public static bool RequiresEncryption(CnCode cn, int version) =>
        Flag.Versions.SupportsEncryption(version) &&
        cn.Value is >= 2000 and <= 2999 or 1014 or 3020;

    /// <summary>按本报文自身的版本判定是否需要加密。</summary>
    public bool RequiresEncryption() => RequiresEncryption(Cn, Flag.Version);

    /// <summary>构造完整明文数据段（QN=...;CP=&&...&&）。</summary>
    public string BuildPlainDataSegment()
    {
        var sb = new StringBuilder();
        sb.Append("QN=").Append(Qn.Value)
          .Append(";ST=").Append(St.Value)
          .Append(";CN=").Append(Cn.Value)
          .Append(";PW=").Append(Password.Value)
          .Append(";MN=").Append(Mn.Value)
          .Append(";Flag=").Append(Flag.Value);
        if (Fragment is { } f)
            sb.Append(";PNUM=").Append(f.Total).Append(";PNO=").Append(f.Index);
        if (IsReupload)
            sb.Append(";RF=1");
        sb.Append(";CP=&&").Append(Cp).Append("&&");
        return sb.ToString();
    }

    /// <summary>
    /// 序列化为线路帧。cipher/key 为空或 CN 非加密命令时输出明文。
    /// HJ 212—2025 附录 A.2：加密数据区在线路上为 {0xNN,0xNN,...} Hex 文本，
    /// 但长度字段与 CRC 都按加密前的明文数据段计算（示例 2 明文/密文都标 0295、CRC 都标 2200）。
    /// </summary>
    public byte[] Serialize(ICipher? cipher = null, ReadOnlySpan<byte> key = default)
    {
        var plain = BuildPlainDataSegment();
        var plainBytes = Encoding.ASCII.GetBytes(plain);
        var crc = Crc16.ComputeHex(plainBytes);
        var declaredLength = plainBytes.Length; // 明文数据段 ASCII 字符数（标准规定的长度口径）
        if (declaredLength is < 0 or > 9999)
            throw new InvalidOperationException($"数据段长度 {declaredLength} 超出 4 位字段范围");

        var encrypt = cipher is not null && !key.IsEmpty && RequiresEncryption();
        // 密文帧的数据段是 Hex 文本，其实际字符数 > 明文长度；长度字段仍写明文长度。
        var segmentText = encrypt ? EncryptDataArea(plain, cipher!, key) : plain;

        var prefix = Encoding.ASCII.GetBytes("##" + declaredLength.ToString("D4"));
        var segmentBytes = Encoding.ASCII.GetBytes(segmentText);
        var crcBytes = Encoding.ASCII.GetBytes(crc);
        return [.. prefix, .. segmentBytes, .. crcBytes, (byte)'\r', (byte)'\n'];
    }

    /// <summary>
    /// 从完整线路帧解析报文（含 ##、长度、CRC、\r\n）。
    /// 注意：密文帧的数据段是 Hex 文本、实际字符数大于长度字段（长度字段按明文），
    /// 因此 CRC 与包尾从帧尾部按 \r\n 定位，不能用「6 + 长度字段」计算偏移。
    /// </summary>
    public static Packet Decode(ReadOnlyMemory<byte> frame, ICipher? cipher = null, ReadOnlySpan<byte> key = default)
    {
        var bytes = frame.Span;
        if (bytes.Length < 15 || bytes[0] != (byte)'#' || bytes[1] != (byte)'#')
            throw new FormatException("报文缺少 ## 包头");

        var lengthText = Encoding.ASCII.GetString(bytes.Slice(2, 4));
        if (!int.TryParse(lengthText, out var declaredLength) || declaredLength < 0 || declaredLength > 9999)
            throw new FormatException($"非法长度字段：{lengthText}");

        // 从尾部定位 CRC 与 \r\n（密文帧数据段实际长度大于长度字段）。
        var tail = bytes.Slice(bytes.Length - 2, 2);
        if (tail[0] != (byte)'\r' || tail[1] != (byte)'\n')
            throw new FormatException("报文缺少 \\r\\n 包尾");
        var crcStart = bytes.Length - 6;
        if (crcStart <= 6)
            throw new FormatException("报文长度不足，无法读取数据段与 CRC");

        var segment = bytes.Slice(6, crcStart - 6).ToArray();
        var crcHex = Encoding.ASCII.GetString(bytes.Slice(crcStart, 4));

        var plainSegment = segment;
        if (cipher is not null && !key.IsEmpty &&
            RequiresEncryption(ReadCn(segment), ReadFlagVersion(segment)))
            plainSegment = DecryptDataArea(segment, cipher, key);

        if (!Crc16.Verify(plainSegment, crcHex))
            throw new CrcMismatchException(crcHex, Crc16.ComputeHex(plainSegment));

        // 还原后的明文数据段字符数应与长度字段一致（标准：长度字段按明文计算）。
        if (plainSegment.Length != declaredLength)
            throw new FormatException($"长度字段 {declaredLength:D4} 与明文数据段长度 {plainSegment.Length} 不符");

        var plain = Encoding.ASCII.GetString(plainSegment);
        return ParsePlainDataSegment(plain, crcHex);
    }

    /// <summary>仅解析明文数据段，不校验 CRC（手工粘贴报文时使用）。</summary>
    public static Packet ParsePlainDataSegment(string plain, string? crcHex = null)
    {
        var cpMarker = ";CP=&&";
        var cpIndex = plain.IndexOf(cpMarker, StringComparison.Ordinal);
        if (cpIndex < 0 || !plain.EndsWith("&&", StringComparison.Ordinal))
            throw new FormatException("数据段缺少 CP=&&...&&");

        var header = plain[..cpIndex];
        var cp = plain[(cpIndex + cpMarker.Length)..^2];
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in header.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0) continue;
            fields[part[..eq]] = part[(eq + 1)..];
        }

        if (!fields.TryGetValue("CN", out var cnText))
            throw new FormatException("数据段缺少 CN 字段");

        return new Packet(
            flag: fields.TryGetValue("Flag", out var flag) ? Flag.Parse(flag) : Flag.Create(),
            qn: Qn.Parse(fields.GetValueOrDefault("QN")),
            st: StCode.Parse(fields.GetValueOrDefault("ST")),
            cn: CnCode.Parse(cnText),
            password: Password.Parse(fields.GetValueOrDefault("PW")),
            mn: MnCode.Parse(fields.GetValueOrDefault("MN")),
            cp: cp,
            crcHex: crcHex,
            fragment: fields.TryGetValue("PNUM", out var pnum) && fields.TryGetValue("PNO", out var pno)
                ? new PnumPno(int.Parse(pnum), int.Parse(pno))
                : null,
            isReupload: fields.GetValueOrDefault("RF") == "1");
    }

    /// <summary>从线路数据段读取 Flag 版本（Flag 字段位于 CP 之前，始终为明文）。</summary>
    private static int ReadFlagVersion(ReadOnlySpan<byte> segment)
    {
        var text = Encoding.ASCII.GetString(segment);
        var marker = ";Flag=";
        var i = text.IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return Flag.Version2025;
        var end = text.IndexOf(';', i + marker.Length);
        if (end < 0) end = text.Length;
        return byte.TryParse(text.AsSpan(i + marker.Length, end - i - marker.Length), out var value)
            ? (value >> 2) & 0x3F
            : Flag.Version2025;
    }

    private static CnCode ReadCn(ReadOnlySpan<byte> segment)
    {
        var text = Encoding.ASCII.GetString(segment);
        var marker = ";CN=";
        var i = text.IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) throw new FormatException("数据段缺少 CN 字段");
        var end = text.IndexOf(';', i + marker.Length);
        if (end < 0) end = text.Length;
        return CnCode.Parse(text[(i + marker.Length)..end]);
    }

    /// <summary>
    /// 加密数据区并渲染为标准 {0xNN,...} Hex 文本（附录 A.2）：
    /// 每 16 字符一组加密，不足 16 字符的尾部保留明文；数据段其余字段仍为明文。
    /// </summary>
    private static string EncryptDataArea(string plain, ICipher cipher, ReadOnlySpan<byte> key)
    {
        var marker = "CP=&&";
        var start = plain.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        var cp = plain[start..^2];
        var prefix = plain[..start];
        var cpBytes = Encoding.ASCII.GetBytes(cp);
        var fullGroups = cpBytes.Length / 16 * 16;
        var encrypted = cipher.Encrypt(cpBytes.AsSpan(0, fullGroups), key);
        var tail = Encoding.ASCII.GetString(cpBytes.AsSpan(fullGroups));

        var hex = new StringBuilder("{");
        for (var i = 0; i < encrypted.Length; i++)
        {
            if (i > 0) hex.Append(',');
            hex.Append("0x").Append(encrypted[i].ToString("X2"));
        }
        hex.Append('}').Append(tail);
        return prefix + hex + "&&";
    }

    /// <summary>还原标准 Hex 文本密文区：{0x..} 块解密，尾部不足 16 字符的明文原样保留。</summary>
    private static byte[] DecryptDataArea(byte[] segment, ICipher cipher, ReadOnlySpan<byte> key)
    {
        var marker = Encoding.ASCII.GetBytes("CP=&&");
        var start = IndexOf(segment, marker);
        if (start < 0) throw new FormatException("数据段缺少 CP=&&");
        start += marker.Length;
        var end = segment.Length - 2;
        if (end < start || segment[end] != (byte)'&' || segment[end + 1] != (byte)'&')
            throw new FormatException("数据段缺少 && 结尾");

        var prefix = segment[..start];
        var area = segment[start..end];
        if (area.Length == 0 || area[0] != (byte)'{')
            throw new FormatException("加密数据区缺少标准 {0x..} Hex 文本密文");

        var close = Array.IndexOf(area, (byte)'}');
        if (close < 0) throw new FormatException("密文缺少 } 结束符");
        var cipherBytes = ParseHexList(Encoding.ASCII.GetString(area[..(close + 1)]));
        var tail = area[(close + 1)..];
        var fullGroups = cipherBytes.Length / 16 * 16;
        var decrypted = cipher.Decrypt(cipherBytes.AsSpan(0, fullGroups), key);
        return [.. prefix, .. decrypted, .. cipherBytes[fullGroups..], .. tail, .. Encoding.ASCII.GetBytes("&&")];
    }

    private static byte[] ParseHexList(string text)
    {
        var tokens = text.Trim('{', '}').Split(',', StringSplitOptions.RemoveEmptyEntries);
        var result = new byte[tokens.Length];
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i].Trim();
            if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) token = token[2..];
            result[i] = Convert.ToByte(token, 16);
        }
        return result;
    }

    private static int IndexOf(byte[] source, byte[] pattern)
    {
        for (var i = 0; i <= source.Length - pattern.Length; i++)
        {
            var match = true;
            for (var j = 0; j < pattern.Length; j++)
            {
                if (source[i + j] == pattern[j]) continue;
                match = false;
                break;
            }
            if (match) return i;
        }
        return -1;
    }
}

public sealed class CrcMismatchException(string expected, string actual)
    : Exception($"CRC 校验失败：报文={expected}，重算={actual}")
{
    public string Expected { get; } = expected;
    public string Actual { get; } = actual;
}
