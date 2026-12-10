using FluentAssertions;
using HJ212.Application.Ports;
using HJ212.Application.Services;
using HJ212.Presentation.Avalonia.Services;
using HJ212.Presentation.Avalonia.ViewModels;
using System.Diagnostics;
using Xunit;

namespace HJ212.Infrastructure.Tests;

public class MainWindowPreferencesTests
{
    [Fact]
    public void ViewModel_保存后创建新实例应恢复网络报文及其他配置()
    {
        var store = new MemoryPreferencesStore();
        var first = new MainWindowViewModel(new NullLogExportService(), store);
        first.Host = "192.168.10.20";
        first.Port = "9001";
        first.Pw = "654321";
        first.ManualCp = "DataTime=20261207120000;w01018-Rtd=1.2,w01018-Flag=N";
        first.HeartbeatSeconds = "30";
        first.ReportSeconds = 15;
        first.ResponseCp3018 = "PolId=w01018;Stime=50";
        first.FaultProbability = 25;
        first.SimpleLogView = true;

        first.FlushPreferences();
        var restored = new MainWindowViewModel(new NullLogExportService(), store);

        restored.Host.Should().Be("192.168.10.20");
        restored.Port.Should().Be("9001");
        restored.Pw.Should().Be("654321");
        restored.ManualCp.Should().Be(first.ManualCp);
        restored.ManualCn.Should().Be(first.ManualCn);
        restored.HeartbeatSeconds.Should().Be("30");
        restored.ReportSeconds.Should().Be(15);
        restored.ResponseCp3018.Should().Be("PolId=w01018;Stime=50");
        restored.FaultProbability.Should().Be(25);
        restored.SimpleLogView.Should().BeTrue();
        restored.Status.Should().Be("已恢复上次配置");
    }

    [Fact]
    public void ViewModel_恢复旧版不支持的命令时应回退且不套用旧CP()
    {
        var store = new MemoryPreferencesStore
        {
            Current = new UserPreferences
            {
                StandardIndex = 1, // 2005
                ManualCn = "9015",
                CommandVariantId = "9015",
                ManualCp = "旧版不支持的心跳 CP",
                AutoHeartbeat = true
            }
        };

        var restored = new MainWindowViewModel(new NullLogExportService(), store);

        restored.ManualCn.Should().Be("2011");
        restored.ManualCp.Should().NotBe("旧版不支持的心跳 CP");
        restored.AutoHeartbeat.Should().BeFalse();
    }

    [Fact]
    public void ViewModel_默认主题应为跟随系统且旧配置缺字段时不报错()
    {
        var theme = new RecordingThemeService();
        var store = new MemoryPreferencesStore
        {
            Current = new UserPreferences { Host = "192.168.1.10" } // 旧配置没有 ThemeMode 字段
        };

        var vm = new MainWindowViewModel(new NullLogExportService(), store, theme);

        vm.ThemeModeIndex.Should().Be((int)AppThemeMode.System);
        vm.ThemeModeLabel.Should().Be("外观：跟随系统");
        theme.Applied.Should().ContainSingle().Which.Should().Be(AppThemeMode.System);
    }

    [Fact]
    public void ViewModel_切换主题应立即应用并在新实例中恢复()
    {
        var store = new MemoryPreferencesStore();
        var theme = new RecordingThemeService();
        var vm = new MainWindowViewModel(new NullLogExportService(), store, theme);

        vm.ThemeModeIndex = (int)AppThemeMode.Dark;

        // 切换即生效，无需重启：构造时先应用一次默认主题，随后应用用户选择。
        theme.Applied.Should().Equal(AppThemeMode.System, AppThemeMode.Dark);
        theme.Current.Should().Be(AppThemeMode.Dark);
        vm.ThemeModeLabel.Should().Be("外观：深色");

        vm.FlushPreferences();
        store.Current!.ThemeMode.Should().Be("Dark");

        var restored = new MainWindowViewModel(new NullLogExportService(), store, new RecordingThemeService());
        restored.ThemeModeIndex.Should().Be((int)AppThemeMode.Dark);
    }

    [Fact]
    public void ViewModel_主题候选顺序应与枚举一致且非法配置回退跟随系统()
    {
        var vm = new MainWindowViewModel(new NullLogExportService(), new MemoryPreferencesStore(), new RecordingThemeService());

        vm.ThemeOptions.Should().HaveCount(3);
        vm.ThemeOptions[0].Should().Be("跟随系统");
        vm.ThemeOptions[1].Should().Be("浅色");
        vm.ThemeOptions[2].Should().Be("深色");

        // 越界索引应被夹紧，不得抛异常或产生非法主题。
        vm.ThemeModeIndex = 99;
        vm.ThemeModeIndex.Should().Be((int)AppThemeMode.Dark);

        var broken = new MainWindowViewModel(new NullLogExportService(), new MemoryPreferencesStore
        {
            Current = new UserPreferences { ThemeMode = "不存在的主题" }
        }, new RecordingThemeService());
        broken.ThemeModeIndex.Should().Be((int)AppThemeMode.System);
    }

    [Fact]
    public async Task ViewModel_活跃会话时退出清理应有界完成且幂等()
    {
        // 连接到无监听的地址：连接失败并持续自动重连，制造最苛刻的活跃后台循环。
        var vm = new MainWindowViewModel(new NullLogExportService(), new MemoryPreferencesStore());
        vm.Host = "127.0.0.1";
        vm.Port = "59999";
        vm.ConnectCommand.Execute(null);
        await Task.Delay(1500); // 等重连循环跑起来

        var sw = Stopwatch.StartNew();
        vm.ShutdownForAppExit();
        sw.Stop();

        // 内部有界等待上限 2 秒，加上配置保存与释放，整体不得超过 4 秒。
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(4));

        // 重复调用幂等（窗口 Closing 与看门狗路径可能叠加触发）。
        vm.ShutdownForAppExit();
    }

    private sealed class MemoryPreferencesStore : IUserPreferencesStore
    {
        public UserPreferences? Current { get; set; }
        public UserPreferences? Load() => Current;
        public void Save(UserPreferences preferences) => Current = preferences;
    }

    private sealed class NullLogExportService : ILogExportService
    {
        public Task<string?> PickDirectoryAsync(string? initialDirectory = null) => Task.FromResult<string?>(null);
        public Task CopyToClipboardAsync(string text) => Task.CompletedTask;
    }

    /// <summary>记录主题应用调用，替代真实 Avalonia 应用实例以便断言。</summary>
    private sealed class RecordingThemeService : IThemeService
    {
        public List<AppThemeMode> Applied { get; } = [];

        public AppThemeMode Current { get; private set; } = AppThemeMode.System;

        public void Apply(AppThemeMode mode)
        {
            Applied.Add(mode);
            Current = mode;
        }
    }
}
