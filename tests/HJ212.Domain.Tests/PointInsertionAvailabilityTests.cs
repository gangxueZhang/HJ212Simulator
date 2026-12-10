using FluentAssertions;
using HJ212.Domain.Commands;
using Xunit;

namespace HJ212.Domain.Tests;

public class PointInsertionAvailabilityTests
{
    private static CommandCpVariant Cmd(int cn) => CommandCpCatalog.FirstFieldDeviceFor(cn)!;

    [Fact]
    public void 可插点位的命令_在有系统编码时标记为可用()
    {
        var cmd = Cmd(2011); // 上传污染物实时数据，标准 CP 允许插点位
        cmd.IsPointInsertionAllowed.Should().BeTrue();

        PointInsertionAvailability.ForCommand(cmd, "32").Should().Be(PointAvailability.Available);
    }

    [Fact]
    public void 可插点位的命令_在无系统编码时标记为系统无点位()
    {
        var cmd = Cmd(2011);

        // 土壤/振动/电磁等系统在附录 B 未定义监测点位编码
        PointInsertionAvailability.ForCommand(cmd, "25").Should().Be(PointAvailability.SystemNoPoints);
        PointInsertionAvailability.ForCommand(cmd, "37").Should().Be(PointAvailability.SystemNoPoints);
        PointInsertionAvailability.ForCommand(cmd, null).Should().Be(PointAvailability.SystemNoPoints);
    }

    [Theory]
    [InlineData(1014)]
    [InlineData(1061)]
    [InlineData(3018)]
    [InlineData(3020)]
    public void 固定CP命令_无论系统是否有点位均标记为固定CP(int cn)
    {
        var cmd = Cmd(cn);
        cmd.IsPointInsertionAllowed.Should().BeFalse();

        // 命令限制优先：即便系统有点位编码，也不可插点位。
        PointInsertionAvailability.ForCommand(cmd, "32").Should().Be(PointAvailability.CommandFixedCp);
        PointInsertionAvailability.ForCommand(cmd, "25").Should().Be(PointAvailability.CommandFixedCp);
    }

    [Fact]
    public void 系统下拉_按当前命令的加点能力双向标记()
    {
        // 当前命令允许插点位时，系统侧只取决于附录 B 是否定义编码。
        PointInsertionAvailability.ForSystem("32", commandAllowsInsertion: true).Should().Be(PointAvailability.Available);
        PointInsertionAvailability.ForSystem("25", commandAllowsInsertion: true).Should().Be(PointAvailability.SystemNoPoints);

        // 当前命令为固定 CP 时，任何系统都标为固定 CP（命令限制优先）。
        PointInsertionAvailability.ForSystem("32", commandAllowsInsertion: false).Should().Be(PointAvailability.CommandFixedCp);
        PointInsertionAvailability.ForSystem("25", commandAllowsInsertion: false).Should().Be(PointAvailability.CommandFixedCp);
    }

    [Fact]
    public void 双向判定_对同一组合结论一致()
    {
        // 命令下拉按系统判定、系统下拉按命令判定，同一交集组合结果应相同。
        foreach (var st in new[] { "21", "22", "23", "25", "31", "32", "37", "44", "45" })
        {
            foreach (var cn in new[] { 1014, 2011, 2051, 3018 })
            {
                var cmd = Cmd(cn);
                var fromCommand = PointInsertionAvailability.ForCommand(cmd, st);
                var fromSystem = PointInsertionAvailability.ForSystem(st, cmd.IsPointInsertionAllowed);
                fromCommand.Should().Be(fromSystem, $"ST={st}, CN={cn} 的双向标记应一致");
            }
        }
    }
}
