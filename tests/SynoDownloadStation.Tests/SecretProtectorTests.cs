using SynoDownloadStation.Services;
using Xunit;

namespace SynoDownloadStation.Tests;

public class SecretProtectorTests
{
    [Fact]
    public void ProtectAndUnprotect_RoundTripsUnicodePassword()
    {
        const string password = "PřílišŽluťoučkýKůň!@#$%^&*()_+-=123";

        string encrypted = SecretProtector.Protect(password);
        string decrypted = SecretProtector.Unprotect(encrypted);

        Assert.NotEmpty(encrypted);
        Assert.NotEqual(password, encrypted);
        Assert.Equal(password, decrypted);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Protect_EmptyOrNull_ReturnsEmpty(string? input)
    {
        Assert.Equal(string.Empty, SecretProtector.Protect(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!!not-valid-base64!!!")]
    [InlineData("AAAA")]
    public void Unprotect_InvalidInput_ReturnsEmptyWithoutThrowing(string? input)
    {
        Assert.Equal(string.Empty, SecretProtector.Unprotect(input));
    }
}
