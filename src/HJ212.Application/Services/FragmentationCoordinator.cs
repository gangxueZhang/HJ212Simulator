using System.Text;
using HJ212.Domain.Protocol;

namespace HJ212.Application.Services;

/// <summary>
/// 按 HJ 212—2025 附录 C.2（表 C.55~C.58）组织分包。
/// 标准 8.1.2 规定数据段超 1 024 字符应分包；PNUM/PNO 计入长度，分包标志从源报文继承。
/// </summary>
public static class FragmentationCoordinator
{
    public const int MaxDataSegmentCharacters = 1024;

    public static IReadOnlyList<Packet> Split(Packet source, int maxDataSegmentCharacters = MaxDataSegmentCharacters)
    {
        var limit = Math.Max(200, maxDataSegmentCharacters);
        var overhead = new Packet(
            flag: Flag.Create(version: source.Flag.Version, needReply: source.Flag.NeedReply, hasFragment: true),
            qn: source.Qn, st: source.St, cn: source.Cn, password: source.Password, mn: source.Mn,
            cp: string.Empty, fragment: new PnumPno(999, 999), isReupload: source.IsReupload)
            .BuildPlainDataSegment().Length;
        // 每个分包都要重复携带 DataTime，切片预算需为其预留空间。
        var sharedDataTime = ExtractDataTime(source.Cp);
        var dataTimeCost = string.IsNullOrEmpty(sharedDataTime) ? 0 : sharedDataTime.Length + 1;
        var available = limit - overhead - dataTimeCost;
        if (source.BuildPlainDataSegment().Length <= limit) return [source];

        var chunks = SplitCp(source.Cp, Math.Max(1, available));
        if (chunks.Count <= 1) return [source];

        // 标准附录 C（C.57/C.58）：每个分包都带公共的 DataTime，而非仅首包。
        chunks = chunks.Select(cp => PrependDataTime(cp, sharedDataTime)).ToList();

        // 标准附录 C.57/C.58 的分包 QN 为 17 位时间戳（如 20240601085857534），
        // 在源 QN 的毫秒基准上顺延包序号，保持 17 位且不重复（原实现拼成 20 位违反表 3）。
        var baseQn = source.Qn.Value.Length >= 17 ? source.Qn.Value[..17] : source.Qn.Value;
        var total = chunks.Count;
        return chunks.Select((cp, index) => new Packet(
            flag: Flag.Create(version: source.Flag.Version, needReply: source.Flag.NeedReply, hasFragment: true),
            qn: new Qn(NextQn(baseQn, index + 1)),
            st: source.St,
            cn: source.Cn,
            password: source.Password,
            mn: source.Mn,
            cp: cp,
            fragment: new PnumPno(total, index + 1),
            isReupload: source.IsReupload)).ToList();
    }

    /// <summary>在源 QN 时间戳上顺延若干毫秒，产出仍为 17 位的分包 QN（标准表 3 / 附录 C.58）。</summary>
    private static string NextQn(string baseQn, int sequence)
    {
        if (baseQn.Length == 14) baseQn += "000";
        if (baseQn.Length < 17) baseQn = baseQn.PadLeft(17, '0');
        var text = baseQn[..17];
        if (!DateTime.TryParseExact(text, "yyyyMMddHHmmssfff",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var time))
            return Qn.Now(sequence: sequence).Value;
        // 起始偏移 100ms，避免与新生成的请求/源 QN（常为同一毫秒或其邻近值）碰撞。
        return time.AddMilliseconds(100 + sequence).ToString("yyyyMMddHHmmssfff");
    }

    private static string? ExtractDataTime(string cp)
    {
        foreach (var item in cp.Split(';', StringSplitOptions.RemoveEmptyEntries))
            if (item.StartsWith("DataTime=", StringComparison.Ordinal)) return item;
        return null;
    }

    private static string PrependDataTime(string chunk, string? dataTime)
    {
        if (string.IsNullOrEmpty(dataTime)) return chunk;
        // DataTime 可能不在 CP 首位；只要本分包已有任意 DataTime 字段就不再重复添加，
        // 否则每个分包会出现两个 DataTime，上位机重组时取值二义。
        if (chunk.Split(';').Any(item => item.StartsWith("DataTime=", StringComparison.Ordinal))) return chunk;
        return dataTime + ";" + chunk;
    }

    /// <summary>优先在“;”数据项边界切片；单个超长数据项按字符硬切，保证每包不超限。</summary>
    private static List<string> SplitCp(string cp, int maxChars)
    {
        var items = cp.Split(';', StringSplitOptions.RemoveEmptyEntries);
        var chunks = new List<string>();
        var current = new StringBuilder();

        void Flush()
        {
            if (current.Length == 0) return;
            chunks.Add(current.ToString());
            current.Clear();
        }

        foreach (var item in items)
        {
            if (item.Length > maxChars)
            {
                Flush();
                for (var i = 0; i < item.Length; i += maxChars)
                {
                    var piece = item[i..Math.Min(item.Length, i + maxChars)];
                    chunks.Add(piece);
                }
                continue;
            }

            var extra = (current.Length == 0 ? 0 : 1) + item.Length;
            if (current.Length > 0 && current.Length + extra > maxChars) Flush();
            if (current.Length > 0) current.Append(';');
            current.Append(item);
        }
        Flush();
        return chunks;
    }
}
