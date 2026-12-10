using FluentAssertions;
using HJ212.Application.Ports;
using HJ212.Application.Services;
using HJ212.Domain.Session;
using Xunit;

namespace HJ212.Application.Tests;

public class InteractionTests
{
    [Fact]
    public void TrackSentPacket_应登记数据QN并进入数据上传态()
    {
        var interaction = new Interaction("QN001", 2011, needDataAck: true);
        interaction.TrackSentPacket("QN001");

        interaction.Matches("QN001").Should().BeTrue();
        interaction.SentFragments.Should().Be(1);
        interaction.State.Should().Be(InteractionState.DataUploading);
    }

    [Fact]
    public void Complete_幂等_重复完成不应抛异常()
    {
        var interaction = new Interaction("QN002", 2011, needDataAck: true);
        interaction.TrackSentPacket("QN002");
        interaction.Complete();

        var act = () => interaction.Complete();
        act.Should().NotThrow();
        interaction.State.Should().Be(InteractionState.Completed);
    }

    [Fact]
    public void PurgeExpired_应清理超时交互并移除数据QN别名()
    {
        var store = new SessionStore();
        var interaction = new Interaction("QN003", 2011, needDataAck: true);
        interaction.TrackSentPacket("DATA003");
        store.Save(interaction);
        store.TrackDataQn("QN003", "DATA003");

        // 超时为负数 => 所有未完成交互均过期
        var purged = store.PurgeExpired(TimeSpan.FromMilliseconds(-1));

        purged.Should().ContainSingle().Which.Should().Be("QN003");
        store.Get("QN003").Should().BeNull();
        store.GetByDataQn("DATA003").Should().BeNull();
        interaction.State.Should().Be(InteractionState.TimedOut);
    }

    [Fact]
    public void PurgeExpired_不应清理已完成交互()
    {
        var store = new SessionStore();
        var interaction = new Interaction("QN004", 2011, needDataAck: true);
        interaction.Complete();
        store.Save(interaction);

        store.PurgeExpired(TimeSpan.FromMilliseconds(-1)).Should().BeEmpty();
        store.Get("QN004").Should().NotBeNull();
    }

    [Fact]
    public void Retry_在超时后应将需应答数据交互恢复到数据上传态()
    {
        var interaction = new Interaction("QN005", 2011, needDataAck: true);
        interaction.TrackSentPacket("QN005");
        interaction.Timeout();
        interaction.Retry();

        interaction.State.Should().Be(InteractionState.DataUploading);
        interaction.Retries.Should().Be(1);
    }
}
