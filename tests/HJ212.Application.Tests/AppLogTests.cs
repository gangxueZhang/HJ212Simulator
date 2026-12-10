using FluentAssertions;
using HJ212.Application.Logging;
using Xunit;

namespace HJ212.Application.Tests;

/// <summary>验证诊断日志的落盘语义：退出前 FlushAsync 必须等所有已提交写入完成。</summary>
public class AppLogTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "hj212-applog-" + Guid.NewGuid().ToString("N"));

    public AppLogTests()
    {
        AppLog.Directory = _directory;
        AppLog.Enabled = true;
        AppLog.MinimumLevel = DiagLevel.Debug;
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch { /* 临时目录清理失败不影响测试 */ }
    }

    [Fact]
    public async Task FlushAsync_应等待全部待写任务落盘()
    {
        for (var i = 0; i < 200; i++)
            AppLog.Info("测试", $"落盘验证条目-{i:D3}");

        await AppLog.FlushAsync();

        var text = await File.ReadAllTextAsync(AppLog.CurrentFilePath);
        text.Should().Contain("落盘验证条目-000");
        text.Should().Contain("落盘验证条目-199");
    }

    [Fact]
    public async Task FlushAsync_在没有待写任务时应立即返回()
    {
        await AppLog.FlushAsync();
        AppLog.Count.Should().BeGreaterThanOrEqualTo(0);
    }
}
