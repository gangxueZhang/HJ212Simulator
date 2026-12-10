namespace HJ212.Domain.Protocol;

/// <summary>
/// HJ 212 数据标记 Flag（标准 6.3.3）。
/// bit7~2: 版本号（000000=HJ/T 212—2005, 000001=HJ 212—2017, 000010=HJ 212—2025）
/// bit1   : A，1 表示包含 PNUM/PNO 分包字段
/// bit0   : D，1 表示需要应答
/// </summary>
public readonly record struct Flag(byte Value)
{
    public const int Version2005 = 0b000000;
    public const int Version2017 = 0b000001;
    public const int Version2025 = 0b000010;

    /// <summary>各版本对应的 Flag 版本号（供 UI/JSON 配置使用）。</summary>
    public static class Versions
    {
        public const int V2005 = Version2005;
        public const int V2017 = Version2017;
        public const int V2025 = Version2025;

        /// <summary>把 UI 展示名映射到版本号，未知返回 2025。</summary>
        public static int FromName(string? name) => name switch
        {
            var s when s is not null && s.Contains("2005", StringComparison.Ordinal) => Version2005,
            var s when s is not null && s.Contains("2017", StringComparison.Ordinal) => Version2017,
            _ => Version2025
        };

        public static string NameOf(int version) => version switch
        {
            Version2005 => "HJ/T 212—2005",
            Version2017 => "HJ 212—2017",
            _ => "HJ 212—2025"
        };

        /// <summary>该版本是否支持数据段加密（SM4 为 2025 版新增要求）。</summary>
        public static bool SupportsEncryption(int version) => version == Version2025;
    }

    public static Flag Create(int version = Version2025, bool hasFragment = false, bool needReply = false)
    {
        if (version is < 0 or > 0x3F)
            throw new ArgumentOutOfRangeException(nameof(version), version, "版本号必须位于 0~63");

        var value = (byte)((version << 2) | (hasFragment ? 0x02 : 0) | (needReply ? 0x01 : 0));
        return new Flag(value);
    }

    public static Flag Parse(string text)
    {
        if (!byte.TryParse(text, out var value) || value > 0x3F)
            throw new FormatException($"非法 Flag：{text}");
        return new Flag(value);
    }

    /// <summary>版本号（2025 标准返回 2）。</summary>
    public int Version => (Value >> 2) & 0x3F;

    public bool HasFragment => (Value & 0x02) != 0;

    public bool NeedReply => (Value & 0x01) != 0;

    public bool Is2025 => Version == Version2025;

    public override string ToString() => Value.ToString();
}
