using HJ212.Domain.Protocol;

namespace HJ212.Domain.Commands;

/// <summary>
/// 三版标准的命令能力矩阵。CN 不能脱离版本和方向解释：
/// 例如 1001 在 2005 是上位机设置超限报警时间，在 2025 则是现场机上传硬件序号。
/// 来源：2005 命令列表（PDF 13～15 页）、2017 表 9（PDF 17～19 页）、2025 表 12（PDF 20～22 页）。
/// </summary>
public static class CommandVersionCatalog
{
    private static readonly IReadOnlyDictionary<int, IReadOnlySet<int>> FieldDevice =
        new Dictionary<int, IReadOnlySet<int>>
        {
            [Flag.Version2005] = Codes(
                1011, 1021, 1031, 1041, 1061,
                2011, 2021, 2031, 2041, 2051, 2061, 2071, 2072,
                9011, 9012, 9013, 9014),
            [Flag.Version2017] = Codes(
                1011, 1013, 1061, 1063,
                2011, 2021, 2031, 2041, 2051, 2061, 2081,
                3015, 3017, 3018, 3019, 3020,
                9011, 9012, 9013, 9014),
            [Flag.Version2025] = Codes(
                1001, 1011, 1013, 1014, 1061, 1063,
                2011, 2013, 2021, 2031, 2041, 2051, 2052, 2061, 2062, 2081, 2111,
                3015, 3018, 3019, 3020,
                9011, 9012, 9013, 9014, 9015)
        };

    private static readonly IReadOnlyDictionary<int, IReadOnlySet<int>> UpstreamToDevice =
        new Dictionary<int, IReadOnlySet<int>>
        {
            [Flag.Version2005] = Codes(
                1000, 1001, 1011, 1012, 1021, 1022, 1031, 1032, 1041, 1042, 1061, 1062, 1072,
                2011, 2012, 2021, 2022, 2031, 2041, 2051, 2061, 2071,
                3011, 3012, 3013, 3014,
                9013, 9014),
            [Flag.Version2017] = Codes(
                1000, 1011, 1012, 1061, 1062, 1063, 1064, 1072,
                2011, 2012, 2021, 2022, 2031, 2041, 2051, 2061,
                3011, 3012, 3013, 3014, 3015, 3016, 3017, 3018, 3019, 3020, 3021,
                9013, 9014),
            [Flag.Version2025] = Codes(
                1000, 1002, 1011, 1012, 1014, 1061, 1062, 1063, 1064, 1072,
                2011, 2012, 2013, 2021, 2022, 2031, 2041, 2051, 2052, 2061, 2062,
                3011, 3012, 3013, 3018, 3019, 3020, 3021, 3022, 3024,
                9013, 9014)
        };

    public static bool SupportsFieldDevice(int version, int cn) =>
        FieldDevice.TryGetValue(version, out var codes) && codes.Contains(cn);

    public static bool SupportsUpstreamToDevice(int version, int cn) =>
        UpstreamToDevice.TryGetValue(version, out var codes) && codes.Contains(cn);

    public static bool Supports(int version, CommandDirection direction, int cn) => direction switch
    {
        CommandDirection.DeviceToUpstream => SupportsFieldDevice(version, cn),
        CommandDirection.UpstreamToDevice => SupportsUpstreamToDevice(version, cn),
        CommandDirection.Bidirectional => SupportsFieldDevice(version, cn) || SupportsUpstreamToDevice(version, cn),
        _ => false
    };

    private static IReadOnlySet<int> Codes(params int[] codes) => new HashSet<int>(codes);
}
