using HJ212.Domain.Protocol;

namespace HJ212.Domain.Simulation;

/// <summary>某一版 HJ 212 标准的完整查阅字典；只读参考，不改变实际发包配置。</summary>
public sealed record DictionaryVersionSet(
    int Version,
    string VersionName,
    string Source,
    IReadOnlyList<StDefinition> Systems,
    IReadOnlyList<DictionaryEntry> Parameters,
    IReadOnlyList<DictionaryEntry> InfoFields,
    IReadOnlyList<FieldEntry> Fields,
    IReadOnlyList<CommandEntry> Commands,
    IReadOnlyList<UploadRequirement> UploadRequirements)
{
    /// <summary>按当前版本的 ST 定义及附录 B 类别筛选参数。</summary>
    public IReadOnlyList<DictionaryEntry> ParametersBySt(string? st)
    {
        if (st is null || Systems.All(s => s.Code != st)) return [];
        var categories = Version switch
        {
            Flag.Version2005 => st switch
            {
                "21" or "32" or "33" or "34" => new[] { "水" },
                "22" or "31" => new[] { "气" },
                "23" or "36" => new[] { "噪声" },
                _ => []
            },
            Flag.Version2017 => st switch
            {
                "21" or "24" or "25" or "26" or "32" or "33" or "34" or "35" => new[] { "水" },
                "22" or "27" or "31" or "39" => new[] { "气" },
                "23" or "36" => new[] { "噪声" },
                "51" => new[] { "废气工况" },
                "52" => new[] { "废水工况" },
                _ => []
            },
            _ => st switch
            {
                "21" or "24" or "25" or "26" or "32" or "33" or "34" or "35" => new[] { "水" },
                "22" or "27" or "31" or "39" => new[] { "气" },
                "23" or "36" => new[] { "噪声" },
                "42" => new[] { "气", "废气工况" },
                "43" => new[] { "水", "废水工况" },
                "44" => new[] { "设施用电" },
                "45" => new[] { "关键生产工况" },
                _ => []
            }
        };
        return Parameters.Where(p => categories.Contains(p.Category)).ToArray();
    }
}

/// <summary>三版标准字典目录。旧版使用各自原表，2025 保留现有完整目录。</summary>
public static class DictionaryCatalogs
{
    private static readonly IReadOnlyList<StDefinition> Systems2005 =
    [
        new("21", "地表水监测"), new("22", "空气质量监测"), new("23", "区域环境噪声监测"),
        new("31", "大气环境污染源"), new("32", "地表水体环境污染源"),
        new("33", "地下水体环境污染源"), new("34", "海洋环境污染源"),
        new("35", "土壤环境污染源"), new("36", "声环境污染源"),
        new("37", "振动环境污染源"), new("38", "放射性环境污染源"),
        new("41", "电磁环境污染源"), new("91", "系统交互")
    ];

    private static readonly IReadOnlyList<StDefinition> Systems2017 =
    [
        new("21", "地表水质量监测"), new("22", "空气质量监测"), new("23", "声环境质量监测"),
        new("24", "地下水质量监测"), new("25", "土壤质量监测"), new("26", "海水质量监测"),
        new("27", "挥发性有机物监测"), new("31", "大气环境污染源"),
        new("32", "地表水体环境污染源"), new("33", "地下水体环境污染源"),
        new("34", "海洋环境污染源"), new("35", "土壤环境污染源"),
        new("36", "声环境污染源"), new("37", "振动环境污染源"),
        new("38", "放射性环境污染源"), new("39", "工地扬尘污染源"),
        new("41", "电磁环境污染源"), new("51", "烟气排放过程监控"),
        new("52", "污水排放过程监控"), new("91", "系统交互")
    ];

    /// <summary>2025 表 B.3；原静态目录漏掉了这一组声环境参数。</summary>
    private static readonly IReadOnlyList<DictionaryEntry> Noise2025 =
    [
        new("LA", "A 权声级", "", "dB", "N3.1", "噪声"),
        new("L5", "累计百分声级 L5", "", "dB", "N3.1", "噪声"),
        new("L10", "累计百分声级 L10", "", "dB", "N3.1", "噪声"),
        new("L50", "累计百分声级 L50", "", "dB", "N3.1", "噪声"),
        new("L90", "累计百分声级 L90", "", "dB", "N3.1", "噪声"),
        new("L95", "累计百分声级 L95", "", "dB", "N3.1", "噪声"),
        new("Leq", "等效声级", "", "dB", "N3.1", "噪声"),
        new("Ldn", "昼夜等效声级", "", "dB", "N3.1", "噪声"),
        new("Ld", "昼间等效声级", "", "dB", "N3.1", "噪声"),
        new("Ln", "夜间等效声级", "", "dB", "N3.1", "噪声"),
        new("LMx", "最大的瞬时声级", "", "dB", "N3.1", "噪声"),
        new("LMn", "最小的瞬时声级", "", "dB", "N3.1", "噪声"),
        new("LBg", "背景噪声", "", "dB", "N3.1", "噪声")
    ];

    private static readonly IReadOnlyList<DictionaryEntry> Parameters2025 =
        [.. DictionaryCatalog.Parameters, .. Noise2025];

    public static DictionaryVersionSet ForVersion(int version) => version switch
    {
        Flag.Version2005 => new DictionaryVersionSet(
            version, Flag.Versions.NameOf(version),
            "2005：字段对照表、命令列表（PDF 9～15 页）；附录 B（PDF 17～19 页）",
            Systems2005, Dictionary2005.Parameters, Dictionary2005.InfoFields,
            Dictionary2005.Fields, Dictionary2005.Commands, Dictionary2005.UploadRequirements),
        Flag.Version2017 => new DictionaryVersionSet(
            version, Flag.Versions.NameOf(version),
            "2017：表 4 字段、表 9 命令；附录 B 表 B.1/B.2/B.3/B.5/B.7/B.10",
            Systems2017, Dictionary2017.Parameters, Dictionary2017.InfoFields,
            Dictionary2017.Fields, Dictionary2017.Commands, Dictionary2017.UploadRequirements),
        _ => new DictionaryVersionSet(
            Flag.Version2025, Flag.Versions.NameOf(Flag.Version2025),
            "2025：表 5 字段、表 12 命令、表 16/18 上传要求；附录 B 参数及现场端信息",
            StCatalog.All, Parameters2025, DictionaryCatalog.InfoFields,
            DictionaryCatalog.Fields, DictionaryCatalog.Commands, DictionaryCatalog.UploadRequirements)
    };
}
