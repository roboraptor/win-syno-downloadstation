using SynoDownloadStation.Services;
using Xunit;

namespace SynoDownloadStation.Tests;

public class SynologyErrorMapperTests
{
    [Theory]
    [InlineData(400, "Auth", "jméno nebo heslo")]
    [InlineData(403, "Auth", "2FA")]
    [InlineData(406, "Task", "výchozí cílová složka")]
    [InlineData(105, "Task", "oprávnění")]
    [InlineData(106, "Common", "vypršela")]
    [InlineData(108, "Task", "Nahrání souboru")]
    [InlineData(119, "Common", "SID")]
    public void GetMessage_ReturnsLocalizedCzechError(int code, string context, string expectedSubstring)
    {
        string message = SynologyErrorMapper.GetMessage(code, context);

        Assert.Contains(expectedSubstring, message, StringComparison.OrdinalIgnoreCase);
    }
}
