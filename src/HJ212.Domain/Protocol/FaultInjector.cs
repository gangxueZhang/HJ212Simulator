namespace HJ212.Domain.Protocol;

public enum FaultKind
{
    None,
    CrcError,
    LengthTooLarge,
    LengthTooSmall,
    FieldError,
    TruncatedFrame,
    DuplicateFrame
}

/// <summary>报文级故障注入选项。协议之外的时序故障（不应答/延迟/丢包）由应用服务处理。</summary>
public sealed record FaultInjectionOptions(
    FaultKind Kind = FaultKind.None,
    int ProbabilityPercent = 100,
    string FieldName = "MN");

public static class FaultInjector
{
    /// <summary>
    /// 本次是否真的注入：概率判定的唯一入口。
    /// 发送侧先调用它、再把结果固化进 options（概率改为 0/100），
    /// 保证「日志注入标注」与「线路帧实际扰动」逐条一致，不做两次独立抽样。
    /// </summary>
    public static bool ShouldInject(FaultInjectionOptions? options, Random? random = null)
    {
        if (options is null || options.Kind == FaultKind.None) return false;
        var rng = random ?? Random.Shared;
        return rng.Next(100) < Math.Clamp(options.ProbabilityPercent, 0, 100);
    }

    /// <summary>对已编码帧做可控扰动，返回实际发送的字节。</summary>
    public static byte[] Apply(byte[] frame, FaultInjectionOptions? options, Random? random = null)
    {
        if (options is null || !ShouldInject(options, random)) return frame;

        switch (options.Kind)
        {
            case FaultKind.CrcError:
                return CorruptCrc(frame);
            case FaultKind.LengthTooLarge:
                return ShiftLength(frame, +1);
            case FaultKind.LengthTooSmall:
                return ShiftLength(frame, -1);
            case FaultKind.FieldError:
                return CorruptField(frame, options.FieldName);
            case FaultKind.TruncatedFrame:
                return frame.Length > 2 ? frame[..^2] : frame;
            case FaultKind.DuplicateFrame:
                return [.. frame, .. frame];
            default:
                return frame;
        }
    }

    private static byte[] CorruptCrc(byte[] frame)
    {
        if (frame.Length < 8) return frame;
        var result = (byte[])frame.Clone();
        var index = result.Length - 3; // \r\n 之前的最后一位 CRC
        result[index] = result[index] == (byte)'0' ? (byte)'1' : (byte)'0';
        return result;
    }

    private static byte[] ShiftLength(byte[] frame, int delta)
    {
        if (frame.Length < 6) return frame;
        var text = System.Text.Encoding.ASCII.GetString(frame, 2, 4);
        if (!int.TryParse(text, out var length)) return frame;
        var next = Math.Clamp(length + delta, 0, 9999);
        var result = (byte[])frame.Clone();
        var replacement = System.Text.Encoding.ASCII.GetBytes(next.ToString("D4"));
        Array.Copy(replacement, 0, result, 2, 4);
        return result;
    }

    private static byte[] CorruptField(byte[] frame, string field)
    {
        var marker = System.Text.Encoding.ASCII.GetBytes(";" + field + "=");
        var result = (byte[])frame.Clone();
        for (var i = 0; i <= result.Length - marker.Length - 1; i++)
        {
            var matched = true;
            for (var j = 0; j < marker.Length; j++)
            {
                if (result[i + j] == marker[j]) continue;
                matched = false;
                break;
            }
            if (!matched) continue;
            var target = i + marker.Length;
            result[target] = result[target] == (byte)'A' ? (byte)'B' : (byte)'A';
            return RecalculateCrc(result);
        }
        return result;
    }

    /// <summary>
    /// 改字段值会改变 CRC 覆盖的数据段，必须同步重算 CRC。否则采集器先判 CRC 失败就丢帧，
    /// 根本走不到「错误字段值」的容错分支，字段错误故障会退化成 CRC 错误故障。
    /// 帧结构：## + LEN(4) + 数据段 + CRC(4) + \r\n，CRC 只覆盖数据段（不含长度字段与包尾）。
    /// </summary>
    private static byte[] RecalculateCrc(byte[] frame)
    {
        if (frame.Length < 12) return frame;
        var crcStart = frame.Length - 6;
        var segment = new byte[crcStart - 6];
        Array.Copy(frame, 6, segment, 0, segment.Length);
        var crc = System.Text.Encoding.ASCII.GetBytes(Crc16.ComputeHex(segment));
        if (crc.Length != 4) return frame;
        Array.Copy(crc, 0, frame, crcStart, 4);
        return frame;
    }
}
