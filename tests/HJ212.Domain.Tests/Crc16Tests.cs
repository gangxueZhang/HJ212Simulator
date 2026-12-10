using System.Text;
using FluentAssertions;
using HJ212.Domain.Protocol;
using Xunit;

namespace HJ212.Domain.Tests;

public class Crc16Tests
{
    private const string Mn = "010000A8900016F000169DC0";

    [Fact]
    public void Compute_应复现标准附录A1的空CP示例2200()
    {
        // HJ 212—2025 附录 A.1 示例：87 字符数据段，标准标注 CRC=2200。
        var segment = $"QN=20240601085857223;ST=32;CN=1011;PW=123456;MN={Mn};Flag=9;CP=&&&&";
        segment.Should().HaveLength(87);
        Crc16.ComputeHex(Encoding.ASCII.GetBytes(segment)).Should().Be("2200");
    }

    [Fact]
    public void Compute_应复现标准附录A2示例1的2200()
    {
        // HJ 212—2025 附录 A.2 示例1：295 字符数据段，标准标注 CRC=2200。
        // 与附录 A.1 的 87 字符示例 CRC 相同是标准原文的真实结果，并非印刷占位符。
        var segment = $"QN=20240520210700000;ST=31;CN=2051;PW=123456;MN={Mn};Flag=9;CP=&&"
            + "DataTime=20240520210600;a01011-Min=1.35,a01011-Avg=1.35,a01011-Max=1.35,a01011-Flag=N;"
            + "a01012-Min=9.3,a01012-Avg=9.3,a01012-Max=9.3,a01012-Flag=N;"
            + "a01014-Min=3.20,a01014-Avg=3.211,a01014-Max=3.212,a01014-Flag=N&&";

        segment.Should().HaveLength(295);
        Crc16.ComputeHex(Encoding.ASCII.GetBytes(segment)).Should().Be("2200");
    }

    [Fact]
    public void Compute_应复现标准附录A2示例3的B541()
    {
        // HJ 212—2025 附录 A.2 示例3：234 字符数据段，标准标注 CRC=B541。
        var segment = $"QN=20240520210700000;ST=31;CN=2051;PW=123456;MN={Mn};Flag=9;CP=&&"
            + "DataTime=20240520210600;a01011-Min=1.35,a01011-Avg=1.35,a01011-Max=1.35,a01011-Flag=N;"
            + "a01014-Min=3.20,a01014-Avg=3.20,a01014-Max=3.20,a01014-Flag=N&&";

        segment.Should().HaveLength(234);
        Crc16.ComputeHex(Encoding.ASCII.GetBytes(segment)).Should().Be("B541");
    }

    [Fact]
    public void Compute_不是常见Modbus的crc异或字节写法()
    {
        // 常见 Modbus 写法 crc ^= byte 对 "123456789" 得 4B37，
        // 但 HJ 212 标准写法 (crc >> 8) ^ byte 得 2F80，二者不可混用。
        Crc16.ComputeHex(Encoding.ASCII.GetBytes("123456789")).Should().Be("2F80");
    }

    [Fact]
    public void Verify_用户日志中的帧CRC应通过()
    {
        // 曾误判为坏帧：帧内 CRC=2580 恰是标准算法的正确结果。
        var segment = Encoding.ASCII.GetBytes(
            "QN=20261125105704637;ST=91;CN=9011;PW=123456;MN=010000A8900016F000169DC0;Flag=8;CP=&&QnRtn=9&&");
        Crc16.ComputeHex(segment).Should().Be("2580");
        Crc16.Verify(segment, "2580").Should().BeTrue();
    }
}
