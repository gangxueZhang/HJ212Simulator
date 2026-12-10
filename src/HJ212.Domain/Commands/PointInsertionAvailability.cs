using HJ212.Domain.Simulation;

namespace HJ212.Domain.Commands;

/// <summary>
/// 某「系统 ST × 命令 CN」组合下，能否在报文数据区插入附录 B 监测点位。
/// 区分两种不可插原因，便于 UI 精确提示用户该改系统还是改命令。
/// </summary>
public enum PointAvailability
{
    /// <summary>命令允许插点位且系统定义了点位编码，组合可用。</summary>
    Available,

    /// <summary>命令的数据区为标准固定 CP，禁止插入点位（与系统无关）。</summary>
    CommandFixedCp,

    /// <summary>系统未在附录 B 定义监测点位编码，点位库为空（与命令无关）。</summary>
    SystemNoPoints
}

/// <summary>
/// 点位插入可用性判定：由「命令是否允许插点位」与「系统是否有点位编码」两个正交维度取交集。
/// 命令下拉固定当前系统判断各命令；系统下拉固定当前命令判断各系统，实现双向标记。
/// </summary>
public static class PointInsertionAvailability
{
    /// <summary>命令下拉项标记：固定系统 ST，判断该命令在此时能否插点位。</summary>
    public static PointAvailability ForCommand(CommandCpVariant command, string? st)
    {
        ArgumentNullException.ThrowIfNull(command);
        // 命令限制优先：固定 CP 的命令无论切到哪个系统都不可插点位。
        return !command.IsPointInsertionAllowed
            ? PointAvailability.CommandFixedCp
            : (MonitoringPointCatalog.ForSt(st).Count > 0
                ? PointAvailability.Available
                : PointAvailability.SystemNoPoints);
    }

    /// <summary>系统下拉项标记：固定当前命令，判断该系统能否提供可插入的点位。</summary>
    public static PointAvailability ForSystem(string? st, bool commandAllowsInsertion)
    {
        // 命令限制优先：当前命令为固定 CP 时，所有系统都标为不可插。
        return !commandAllowsInsertion
            ? PointAvailability.CommandFixedCp
            : (MonitoringPointCatalog.ForSt(st).Count > 0
                ? PointAvailability.Available
                : PointAvailability.SystemNoPoints);
    }
}
