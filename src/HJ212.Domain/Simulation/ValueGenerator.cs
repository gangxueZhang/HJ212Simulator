namespace HJ212.Domain.Simulation;

/// <summary>领域服务：按基准值 + 正弦波动 + 高斯噪声生成因子值，并按数据类型格式化。</summary>
public static class ValueGenerator
{
    public static double Generate(ValueProfile profile, DateTimeOffset at, Random? random = null)
    {
        var t = at.ToUnixTimeSeconds();
        var wave = profile.Amplitude * Math.Sin(2 * Math.PI * t / Math.Max(1, profile.PeriodSeconds));
        var noise = profile.NoiseSigma * Gaussian(random ?? Random.Shared);
        var value = profile.BaseValue + wave + noise;
        return profile.ClipToRange ? Math.Clamp(value, profile.Min, profile.Max) : value;
    }

    public static string Format(Factor factor, double value)
    {
        var decimals = factor.DefaultType.DecimalDigits;
        var text = value.ToString("F" + decimals, System.Globalization.CultureInfo.InvariantCulture);
        var integerDigits = factor.DefaultType.IntegerDigits;
        var dot = text.IndexOf('.');
        var intPart = dot < 0 ? text : text[..dot];
        if (intPart.Length > integerDigits && integerDigits > 0)
            text = new string('9', integerDigits) + (dot < 0 ? string.Empty : text[dot..]);
        return text;
    }

    /// <summary>
    /// 构造 CP 数据区。实时数据用 -Rtd（标准表 5/附录 C），历史数据用 Min/Avg/Max/Cou，
    /// 原始监测数据（CN=2013）额外带 -SampleTime。
    /// </summary>
    public static string BuildCp(
        Station station,
        DateTimeOffset at,
        IReadOnlyList<Factor>? factors = null,
        bool includeMinMax = false,
        Random? random = null,
        bool includeSampleTime = false,
        int cumulativeMinutes = 60)
    {
        var selected = (factors ?? station.Factors).Where(f => f.Enabled).ToList();
        var sb = new System.Text.StringBuilder("DataTime=" + at.ToString("yyyyMMddHHmmss"));
        foreach (var factor in selected)
        {
            sb.Append(';');
            if (includeMinMax)
            {
                // 历史数据：为减少随机采样次数，只生成一次值，Min/Max 围绕它做小幅偏移；
                // Cou 为时段累计值（均值 × 累计分钟数），并按标准带上 Flag。
                var avg = Generate(factor.Profile, at, random);
                var min = avg * 0.96;
                var max = avg * 1.04;
                var cou = avg * Math.Max(1, cumulativeMinutes);
                sb.Append(factor.Code).Append("-Cou=").Append(Format(factor, cou))
                  .Append(',').Append(factor.Code).Append("-Min=").Append(Format(factor, min))
                  .Append(',').Append(factor.Code).Append("-Avg=").Append(Format(factor, avg))
                  .Append(',').Append(factor.Code).Append("-Max=").Append(Format(factor, max))
                  .Append(',').Append(factor.Code).Append("-Flag=").Append(factor.Mark);
                if (includeSampleTime)
                    sb.Append(',').Append(factor.Code).Append("-SampleTime=")
                      .Append(at.AddMinutes(-cumulativeMinutes).ToString("yyyyMMddHHmmss"));
            }
            else
            {
                // 实时数据字段为 -Rtd，不是 -Avg（附录 C 所有 2011 示例均为 Rtd）。
                sb.Append(factor.Code).Append("-Rtd=").Append(Format(factor, Generate(factor.Profile, at, random)))
                  .Append(',').Append(factor.Code).Append("-Flag=").Append(factor.Mark);
                if (includeSampleTime)
                    sb.Append(',').Append(factor.Code).Append("-SampleTime=")
                      .Append(at.ToString("yyyyMMddHHmmss"));
            }
        }
        return sb.ToString();
    }

    private static double Gaussian(Random random)
    {
        // Box-Muller，钳制极端值避免模拟数据出现离谱尖峰。
        var u1 = Math.Max(double.Epsilon, random.NextDouble());
        var u2 = random.NextDouble();
        return Math.Clamp(Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2), -4, 4);
    }
}
