namespace HJ212.Domain.Simulation;

/// <summary>因子缺省数据类型，如 N5.1、N3.2、N1、S4 等。</summary>
public readonly record struct DataType(string Text)
{
    public static DataType Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new FormatException("数据类型不能为空");
        return new DataType(text);
    }

    public int IntegerDigits
    {
        get
        {
            // N10.2 → 10，N5.1 → 5，N1 → 1，S4 → 4；取字母之后的整数位数字个数。
            var digits = new string(Text.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray());
            return int.TryParse(digits, out var value) ? value : 0;
        }
    }

    public int DecimalDigits
    {
        get
        {
            // 标准表 4：N14.2 = 14 位整数 + 2 位小数；小数位是数值而非字符个数。
            var dot = Text.IndexOf('.');
            if (dot < 0) return 0;
            var digits = new string(Text[(dot + 1)..].TakeWhile(char.IsDigit).ToArray());
            return int.TryParse(digits, out var value) ? value : 0;
        }
    }

    public override string ToString() => Text;
}

/// <summary>数据标记（设备状态与工况状态）。</summary>
public enum DataMark
{
    N, D, C, M, T, Td, St, Stc, Sth, Sd, B, F, Sr
}

/// <summary>因子值的生成参数。</summary>
public sealed record ValueProfile(
    double BaseValue,
    double Amplitude = 0,
    double NoiseSigma = 0,
    double PeriodSeconds = 300,
    double Min = double.NegativeInfinity,
    double Max = double.PositiveInfinity,
    bool ClipToRange = true);

/// <summary>一个监测因子。</summary>
public sealed class Factor
{
    public Factor(string code, string name, DataType defaultType, ValueProfile profile, DataMark mark = DataMark.N, bool enabled = true)
    {
        if (string.IsNullOrWhiteSpace(code)) throw new ArgumentException("因子编码不能为空", nameof(code));
        Code = code;
        Name = name;
        DefaultType = defaultType;
        Profile = profile;
        Mark = mark;
        Enabled = enabled;
    }

    public string Code { get; }
    public string Name { get; }
    public DataType DefaultType { get; }
    public ValueProfile Profile { get; }
    public DataMark Mark { get; set; }
    public bool Enabled { get; set; }

    /// <summary>字段后缀，如 Min / Avg / Max / Flag / Zs。</summary>
    public IReadOnlyList<string> Fields { get; init; } = ["Avg", "Flag"];
}

/// <summary>采样间隔配置，单位秒。</summary>
public sealed record SamplingConfig(int RtdInterval = 10, int MinInterval = 60, int HourInterval = 3600, int DayInterval = 86400);

/// <summary>密钥材料。密钥值只在内存中保存，日志与 UI 只显示掩码。</summary>
public sealed class KeyMaterial
{
    public KeyMaterial(string initialKey, DateTimeOffset createdAt)
    {
        if (string.IsNullOrEmpty(initialKey)) throw new ArgumentException("初始密钥不能为空", nameof(initialKey));
        InitialKey = initialKey;
        CreatedAt = createdAt;
        CurrentKey = initialKey;
    }

    public string InitialKey { get; }
    public string CurrentKey { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public void Update(string newKey, DateTimeOffset at)
    {
        if (string.IsNullOrEmpty(newKey)) throw new ArgumentException("新密钥不能为空", nameof(newKey));
        CurrentKey = newKey;
        CreatedAt = at;
    }

    public static string Mask(string key) =>
        key.Length <= 4 ? new string('*', key.Length) : key[..2] + new string('*', Math.Min(8, key.Length - 4)) + key[^2..];
}

/// <summary>现场机聚合根：一个可独立运行的模拟设备。</summary>
public sealed class Station
{
    public Station(string name, string mn, string password, string st, IReadOnlyList<Factor> factors, SamplingConfig? sampling = null, KeyMaterial? keys = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("名称不能为空", nameof(name));
        Name = name;
        Mn = Domain.Protocol.MnCode.Parse(mn);
        Password = Domain.Protocol.Password.Parse(password);
        St = Domain.Protocol.StCode.Parse(st);
        Factors = factors;
        Sampling = sampling ?? new SamplingConfig();
        Keys = keys ?? new KeyMaterial(new string('0', 16), DateTimeOffset.UtcNow);
    }

    public string Name { get; }
    public Domain.Protocol.MnCode Mn { get; }
    public Domain.Protocol.Password Password { get; }
    public Domain.Protocol.StCode St { get; }
    public IReadOnlyList<Factor> Factors { get; }
    public SamplingConfig Sampling { get; }
    public KeyMaterial Keys { get; }
}
