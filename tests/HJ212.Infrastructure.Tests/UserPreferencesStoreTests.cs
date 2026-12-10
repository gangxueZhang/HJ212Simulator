using FluentAssertions;
using HJ212.Application.Services;
using HJ212.Infrastructure.Persistence;
using Xunit;

namespace HJ212.Infrastructure.Tests;

public sealed class UserPreferencesStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "HJ212Simulator.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void SaveLoad_网络报文及其他配置应完整往返()
    {
        var path = Path.Combine(_directory, "settings.json");
        var store = new JsonUserPreferencesStore(path);
        var expected = new UserPreferences
        {
            Host = "192.168.10.20",
            Port = "9001",
            StandardIndex = 2,
            ManualCn = "2051",
            CommandVariantId = "2051",
            ManualCp = "DataTime=20261207120000;w01018-Rtd=1.2",
            HeartbeatSeconds = "30",
            EnableSm4 = true,
            Key = "0123456789abcdef",
            ResponseCp3018 = "PolId=w01018;Stime=50",
            FaultProbability = 25,
            SimpleLogView = true
        };

        store.Save(expected);
        var actual = store.Load();

        actual.Should().NotBeNull();
        actual!.Host.Should().Be(expected.Host);
        actual.Port.Should().Be(expected.Port);
        actual.StandardIndex.Should().Be(expected.StandardIndex);
        actual.ManualCn.Should().Be(expected.ManualCn);
        actual.CommandVariantId.Should().Be(expected.CommandVariantId);
        actual.ManualCp.Should().Be(expected.ManualCp);
        actual.HeartbeatSeconds.Should().Be(expected.HeartbeatSeconds);
        actual.EnableSm4.Should().BeTrue();
        actual.Key.Should().Be(expected.Key);
        actual.ResponseCp3018.Should().Be(expected.ResponseCp3018);
        actual.FaultProbability.Should().Be(expected.FaultProbability);
        actual.SimpleLogView.Should().BeTrue();
        File.Exists(path + ".tmp").Should().BeFalse("原子写入后不应残留临时文件");
    }

    [Fact]
    public void Load_配置不存在或损坏时应返回空而不是阻止启动()
    {
        var path = Path.Combine(_directory, "settings.json");
        var store = new JsonUserPreferencesStore(path);
        store.Load().Should().BeNull();

        Directory.CreateDirectory(_directory);
        File.WriteAllText(path, "{not valid json");
        store.Load().Should().BeNull();
    }

    [Fact]
    public void Load_旧配置缺少新增字段时应保留空值供界面使用默认值()
    {
        var path = Path.Combine(_directory, "settings.json");
        Directory.CreateDirectory(_directory);
        File.WriteAllText(path, "{\"Host\":\"10.0.0.8\",\"Port\":\"8001\"}");
        var store = new JsonUserPreferencesStore(path);

        var actual = store.Load();

        actual.Should().NotBeNull();
        actual!.Host.Should().Be("10.0.0.8");
        actual.Port.Should().Be("8001");
        actual.ManualCp.Should().BeNull();
        actual.AutoHeartbeat.Should().BeNull();
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
