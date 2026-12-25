using SynoDownloadStation.Services;
using Xunit;

namespace SynoDownloadStation.Tests;

public class UrlHelperTests
{
    [Theory]
    [InlineData("192.168.1.50:5001", "https://192.168.1.50:5001")]
    [InlineData("192.168.1.50:5001/", "https://192.168.1.50:5001")]
    [InlineData("192.168.1.50:5000/", "http://192.168.1.50:5000")]
    [InlineData("  https://nas.example.cz:5001/// ", "https://nas.example.cz:5001")]
    [InlineData("nas.local", "http://nas.local")]
    public void NormalizeServerUrl_ReturnsExpectedUrl(string input, string expected)
    {
        Assert.Equal(expected, UrlHelper.NormalizeServerUrl(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://192.168.1.50")]
    [InlineData("http://")]
    public void NormalizeServerUrl_InvalidInput_ThrowsArgumentException(string input)
    {
        Assert.Throws<ArgumentException>(() => UrlHelper.NormalizeServerUrl(input));
    }

    [Theory]
    [InlineData("magnet:?xt=urn:btih:0123456789abcdef", true)]
    [InlineData("https://example.com/linux.iso", true)]
    [InlineData("HTTP://example.com/a.torrent", true)]
    [InlineData("ftp://example.com/file.zip", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("magnet:", false)]
    [InlineData("not a url", false)]
    public void IsValidDownloadUrl_ValidatesPrefixes(string input, bool expected)
    {
        Assert.Equal(expected, UrlHelper.IsValidDownloadUrl(input));
    }

    [Fact]
    public void SanitizeAsciiFileName_RemovesDiacriticsAndUnsafeChars()
    {
        string sanitized = UrlHelper.SanitizeAsciiFileName("příliš_žluťoučký \"test\".torrent");

        Assert.Equal("prilis_zlutoucky _test_.torrent", sanitized);
        Assert.All(sanitized, c => Assert.InRange(c, (char)32, (char)126));
    }

    [Fact]
    public void SanitizeAsciiFileName_ReplacesForbiddenPathAndHeaderChars()
    {
        string sanitized = UrlHelper.SanitizeAsciiFileName("a/b\\c:d*e?f<g>h|i;j'k.torrent");

        Assert.Equal("a_b_c_d_e_f_g_h_i_j_k.torrent", sanitized);
    }
}
