namespace HJ212.Domain.Protocol;

/// <summary>命令码 CN。</summary>
public readonly record struct CnCode(int Value)
{
    public static readonly CnCode QnRtn = new(9011);
    public static readonly CnCode ExeRtn = new(9012);
    public static readonly CnCode NotifyRtn = new(9013);
    public static readonly CnCode DataRtn = new(9014);
    public static readonly CnCode Heartbeat = new(9015);
    public static readonly CnCode RealTime = new(2011);
    public static readonly CnCode Minute = new(2051);
    public static readonly CnCode Hour = new(2061);
    public static readonly CnCode Day = new(2031);

    public static CnCode Parse(string text)
    {
        if (!int.TryParse(text, out var value))
            throw new FormatException($"非法 CN：{text}");
        return new CnCode(value);
    }

    public override string ToString() => Value.ToString();
}

/// <summary>污染类型编码 ST。</summary>
public readonly record struct StCode(string Value)
{
    public const string Air = "31";
    public const string Water = "32";
    public const string Power = "44";
    public const string WorkingCondition = "45";
    public const string Platform = "91";

    public static StCode Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length != 2 || !text.All(char.IsDigit))
            throw new FormatException($"非法 ST：{text}");
        return new StCode(text);
    }

    public override string ToString() => Value;
}

/// <summary>报文时间标记 QN，标准格式 yyyyMMddHHmmssfff（17 位）。</summary>
public readonly record struct Qn(string Value)
{
    private static readonly object SequenceGate = new();
    private static long _lastUnixMs = -1;

    /// <summary>
    /// 生成标准 17 位 QN，并保证同一进程内单调递增不重复。
    /// reserveMs 为后续分包 QN 预留毫秒空间（分包在源 QN 上顺延 100+序号），
    /// 使并发/相邻请求的数据 QN 与分包 QN 不会撞号。
    /// </summary>
    public static Qn Unique(DateTimeOffset now, int reserveMs = 0)
    {
        var ms = now.ToUnixTimeMilliseconds();
        lock (SequenceGate)
        {
            if (ms <= _lastUnixMs) ms = _lastUnixMs + 1;
            _lastUnixMs = ms + Math.Max(0, reserveMs);
        }
        return new Qn(DateTimeOffset.FromUnixTimeMilliseconds(ms).ToString("yyyyMMddHHmmssfff"));
    }

    /// <summary>
    /// 生成标准 QN：17 位 yyyyMMddHHmmssfff（表 3 的“长度 20”含 "QN=" 3 字符）。
    /// sequence 仅用于在同毫秒内产生可区分的时间戳，不额外追加位数。
    /// </summary>
    public static Qn Now(TimeProvider? clock = null, int sequence = 0)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().DateTime;
        return new Qn(now.AddMilliseconds(sequence).ToString("yyyyMMddHHmmssfff"));
    }

    public static Qn Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length is < 14 or > 17 || !text.All(char.IsDigit))
            throw new FormatException($"非法 QN：{text}");
        return new Qn(text.Length == 14 ? text + "000" : text);
    }

    public override string ToString() => Value;
}

/// <summary>访问密码 PW。</summary>
public readonly record struct Password(string Value)
{
    public const string Default = "123456";

    public static Password Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new FormatException("PW 不能为空");
        return new Password(text);
    }

    public override string ToString() => Value;
}

/// <summary>现场机唯一标识 MN。</summary>
public readonly record struct MnCode(string Value)
{
    public const string Sample = "010000A8900016F000169DC0";

    public static MnCode Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new FormatException("MN 不能为空");
        return new MnCode(text);
    }

    public override string ToString() => Value;
}

/// <summary>分包信息 PNUM/PNO，PNO 从 1 开始。</summary>
public readonly record struct PnumPno
{
    public PnumPno(int total, int index)
    {
        if (total < 1) throw new ArgumentOutOfRangeException(nameof(total));
        if (index < 1 || index > total) throw new ArgumentOutOfRangeException(nameof(index));
        Total = total;
        Index = index;
    }

    public int Total { get; }
    public int Index { get; }

    public bool IsLast => Index == Total;

    public override string ToString() => $"PNUM={Total};PNO={Index}";
}
