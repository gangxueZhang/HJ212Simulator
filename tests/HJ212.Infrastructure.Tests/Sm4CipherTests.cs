using System.Text;
using FluentAssertions;
using HJ212.Domain.Protocol;
using HJ212.Infrastructure.Crypto;
using Xunit;

namespace HJ212.Infrastructure.Tests;

public class Sm4CipherTests
{
    private static readonly byte[] Key = Encoding.ASCII.GetBytes("0000000000000000");

    [Fact]
    public void Encrypt_首组密文应与标准附录A2示例一致()
    {
        var firstGroup = Encoding.ASCII.GetBytes("DataTime=2024052");
        var cipher = new Sm4Cipher();
        Convert.ToHexString(cipher.Encrypt(firstGroup, Key))
            .Should().Be("E43E159ACFAB242CB53155FB8B9281A1");
    }

    [Fact]
    public void EncryptDecrypt_应可往返()
    {
        var cipher = new Sm4Cipher();
        var plain = Encoding.ASCII.GetBytes("0123456789abcdefXYZ");
        var encrypted = cipher.Encrypt(plain.AsSpan(0, 16), Key);
        var decrypted = cipher.Decrypt(encrypted, Key);
        Encoding.ASCII.GetString(decrypted).Should().Be("0123456789abcdef");
    }
}
