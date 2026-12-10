using FluentAssertions;
using HJ212.Application.Services;
using Xunit;

namespace HJ212.Application.Tests;

/// <summary>
/// 验证密钥按 MN 隔离：一台现场机收到 1014 更新密钥，不影响另一台的解密密钥。
/// </summary>
public class KeyRegistryTests
{
    private const string InitialKey = "0000000000000000";
    private const string MnA = "010000A8900016F000169DC0";
    private const string MnB = "MN001";

    [Fact]
    public void 新MN首次出现应使用配置的初始密钥()
    {
        var registry = new KeyRegistry(InitialKey);

        registry.Get(MnB).Should().Be(InitialKey);
        registry.IsRegistered(MnB).Should().BeTrue();
        registry.ConfiguredInitialKey.Should().Be(InitialKey);
    }

    [Fact]
    public void 更新某MN密钥不影响其它MN()
    {
        var registry = new KeyRegistry(InitialKey);
        registry.Get(MnA);
        registry.Get(MnB);

        registry.Update(MnA, "1234567890abcdef", DateTimeOffset.UtcNow);

        registry.Get(MnA).Should().Be("1234567890abcdef");
        registry.Get(MnB).Should().Be(InitialKey);
    }

    [Fact]
    public void 相同密文的两个MN各自取密钥互不干扰()
    {
        // 复现用户场景：两个 MN 的 1014 帧密文区完全相同（同一初始密钥加密），
        // 旧 MN 的帧先处理并把密钥切成新值，MN001 的帧仍应能用原密钥解开。
        var registry = new KeyRegistry(InitialKey);

        registry.Get(MnA).Should().Be(InitialKey);
        registry.Get(MnB).Should().Be(InitialKey);

        registry.Update(MnA, "ABCDEF1234567890", DateTimeOffset.UtcNow);

        registry.Get(MnB).Should().Be(InitialKey, "MN001 未被更新，必须仍用初始密钥解密自己的帧");
        registry.Get(MnA).Should().Be("ABCDEF1234567890");
    }

    [Fact]
    public void 密钥归一化去除首尾空白()
    {
        var registry = new KeyRegistry("  1234567890abcdef ");

        registry.Get(MnA).Should().Be("1234567890abcdef");
    }

    [Fact]
    public void Configure_用户改配置应重置所有MN槽位()
    {
        var registry = new KeyRegistry(InitialKey);
        registry.Update(MnA, "BBBBBBBBBBBBBBBB", DateTimeOffset.UtcNow);
        registry.Update(MnB, "CCCCCCCCCCCCCCCC", DateTimeOffset.UtcNow);

        registry.Configure("DDDDDDDDDDDDDDDD");

        registry.Get(MnA).Should().Be("DDDDDDDDDDDDDDDD");
        registry.Get(MnB).Should().Be("DDDDDDDDDDDDDDDD");
        registry.ConfiguredInitialKey.Should().Be("DDDDDDDDDDDDDDDD");
    }

    [Fact]
    public void Configure_空配置应恢复明文语义()
    {
        var registry = new KeyRegistry(InitialKey);
        registry.Configure(string.Empty);
        registry.Get("任意MN").Should().BeEmpty();
    }
}
