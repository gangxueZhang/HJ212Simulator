using System.Text;
using FluentAssertions;
using HJ212.Domain.Protocol;
using Xunit;

namespace HJ212.Domain.Tests;

/// <summary>
/// 故障注入器（报文级）的行为验证：6 种故障是否真正改变线路帧、概率是否生效、
/// 以及注入后 CRC 是否仍然有效（决定采集器能否解析到「字段/长度错误」而非被 CRC 直接丢弃）。
/// </summary>
public class FaultInjectionTests
{
    private static byte[] Frame() => new Packet(
        Flag.Create(needReply: true), new Qn("20261123120000001"), new StCode(StCode.Platform),
        new CnCode(2011), new Password("123456"), new MnCode(MnCode.Sample),
        "DataTime=20261123120000;w01018-Rtd=1.00").Serialize();

    private static string Text(byte[] f) => Encoding.ASCII.GetString(f);

    /// <summary>确定性随机源：让「触发概率」可精确断言而非碰运气。</summary>
    private sealed class FixedRandom(int value) : Random
    {
        public override int Next(int maxValue) => Math.Clamp(value, 0, maxValue - 1);
    }

    [Fact]
    public void 无故障或空配置应原样返回()
    {
        var frame = Frame();
        FaultInjector.Apply(frame, null).Should().BeSameAs(frame);
        FaultInjector.Apply(frame, new FaultInjectionOptions(FaultKind.None)).Should().BeSameAs(frame);
    }

    [Fact]
    public void CRC错误应破坏校验值且解码端应判CRC失败()
    {
        var frame = Frame();
        var injected = FaultInjector.Apply(frame, new FaultInjectionOptions(FaultKind.CrcError));
        var text = Text(injected);

        text.Should().HaveLength(frame.Length, "CRC 错误只改值，不应增删字节");
        text[^6..^2].Should().NotBe(Text(frame)[^6..^2], "CRC 四位应被改动");
        text.Should().EndWith("\r\n");
        var act = () => Packet.Decode(injected);
        act.Should().Throw<CrcMismatchException>();
    }

    [Fact]
    public void 长度偏大应使长度字段加一且CRC仍有效()
    {
        var frame = Frame();
        var injected = FaultInjector.Apply(frame, new FaultInjectionOptions(FaultKind.LengthTooLarge));
        var originalLength = int.Parse(Text(frame)[2..6]);
        var declared = int.Parse(Text(injected)[2..6]);

        declared.Should().Be(originalLength + 1);
        // 长度字段不在 CRC 覆盖范围内，注入后 CRC 应仍然有效：
        // 采集器先过 CRC、再撞「长度字段与数据段不符」，才能针对性测试长度容错。
        var act = () => Packet.Decode(injected);
        act.Should().Throw<FormatException>().WithMessage("*长度字段*不符*");
    }

    [Fact]
    public void 长度偏小应使长度字段减一且CRC仍有效()
    {
        var frame = Frame();
        var injected = FaultInjector.Apply(frame, new FaultInjectionOptions(FaultKind.LengthTooSmall));
        var originalLength = int.Parse(Text(frame)[2..6]);
        var declared = int.Parse(Text(injected)[2..6]);

        declared.Should().Be(originalLength - 1);
        var act = () => Packet.Decode(injected);
        act.Should().Throw<FormatException>().WithMessage("*长度字段*不符*");
    }

    [Fact]
    public void 字段错误应改变MN值且CRC仍有效()
    {
        var frame = Frame();
        var injected = FaultInjector.Apply(frame, new FaultInjectionOptions(FaultKind.FieldError));
        var original = Packet.Decode(frame);

        injected.Should().NotBeSameAs(frame);
        Text(injected).Should().NotBe(Text(frame), "字段值应被改动");
        // 关键：字段错误若不同步重算 CRC，采集器会直接判 CRC 失败并丢弃，
        // 根本走不到「错误字段值」的容错分支，故障注入就失去意义。
        var act = () => Packet.Decode(injected);
        act.Should().NotThrow<CrcMismatchException>();
        Packet.Decode(injected).Mn.Value.Should().NotBe(original.Mn.Value);
    }

    [Fact]
    public void 字段错误应支持指定字段名()
    {
        var frame = Frame();
        var injected = FaultInjector.Apply(frame, new FaultInjectionOptions(FaultKind.FieldError, 100, "PW"));

        Text(injected).Should().Contain(";PW=");
        Text(injected).Should().NotBe(Text(frame));
        var act = () => Packet.Decode(injected);
        act.Should().NotThrow<CrcMismatchException>();
    }

    [Fact]
    public void 字段错误找不到目标字段时应保持帧内容不变()
    {
        var frame = Frame();
        var injected = FaultInjector.Apply(frame,
            new FaultInjectionOptions(FaultKind.FieldError, 100, "NotExistField"));
        Text(injected).Should().Be(Text(frame));
    }

    [Fact]
    public void 半包断流应去掉包尾但保留CRC位()
    {
        var frame = Frame();
        var injected = FaultInjector.Apply(frame, new FaultInjectionOptions(FaultKind.TruncatedFrame));

        injected.Length.Should().Be(frame.Length - 2);
        Text(injected).Should().NotEndWith("\r\n");
    }

    [Fact]
    public void 重复帧应拼接两个完整帧()
    {
        var frame = Frame();
        var injected = FaultInjector.Apply(frame, new FaultInjectionOptions(FaultKind.DuplicateFrame));
        var text = Text(injected);

        injected.Length.Should().Be(frame.Length * 2);
        text.Should().Be(Text(frame) + Text(frame));
    }

    [Fact]
    public void 概率为零应永不注入()
    {
        var frame = Frame();
        var injected = FaultInjector.Apply(frame,
            new FaultInjectionOptions(FaultKind.CrcError, 0), new FixedRandom(0));
        Text(injected).Should().Be(Text(frame));
    }

    [Fact]
    public void 概率百分百应必定注入()
    {
        var frame = Frame();
        var injected = FaultInjector.Apply(frame,
            new FaultInjectionOptions(FaultKind.CrcError, 100), new FixedRandom(99));
        Text(injected).Should().NotBe(Text(frame));
    }

    [Theory]
    [InlineData(10, 50, true)]
    [InlineData(80, 50, false)]
    [InlineData(0, 1, true)]
    [InlineData(99, 99, false)]
    public void 触发概率应按百分比命中(int roll, int probability, bool shouldInject)
    {
        var frame = Frame();
        var injected = FaultInjector.Apply(frame,
            new FaultInjectionOptions(FaultKind.CrcError, probability), new FixedRandom(roll));
        (Text(injected) != Text(frame)).Should().Be(shouldInject);
    }

    [Fact]
    public void 概率超界应被钳制而不抛异常()
    {
        var frame = Frame();
        var low = FaultInjector.Apply(frame,
            new FaultInjectionOptions(FaultKind.CrcError, -10), new FixedRandom(0));
        var high = FaultInjector.Apply(frame,
            new FaultInjectionOptions(FaultKind.CrcError, 500), new FixedRandom(99));

        Text(low).Should().Be(Text(frame), "负概率按 0 处理");
        Text(high).Should().NotBe(Text(frame), "超 100 按 100 处理");
    }

    [Fact]
    public void 极短帧不应抛异常()
    {
        byte[] tiny = [.. Encoding.ASCII.GetBytes("##")];
        var act = () => FaultInjector.Apply(tiny, new FaultInjectionOptions(FaultKind.CrcError));
        act.Should().NotThrow();
    }
}
