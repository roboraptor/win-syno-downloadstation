using SynoDownloadStation.Services;
using Xunit;

namespace SynoDownloadStation.Tests;

public class SingleInstanceServiceTests
{
    [Fact]
    public async Task SecondaryInstance_ForwardsArgumentToPrimary()
    {
        string instanceId = "SynoDsTest_" + Guid.NewGuid().ToString("N");
        var received = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var primary = new SingleInstanceService(instanceId);
        using var secondary = new SingleInstanceService(instanceId);

        Assert.True(primary.TryStartPrimary(arg => received.TrySetResult(arg)));
        Assert.False(secondary.TryStartPrimary(_ => { }));

        const string sampleArg = @"C:\Downloads\ubuntu.torrent";
        Assert.True(secondary.NotifyPrimaryInstance(sampleArg));

        string? result = await received.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(sampleArg, result);
    }

    [Fact]
    public async Task SecondaryInstance_WithoutArg_SendsNullShowSignal()
    {
        string instanceId = "SynoDsTest_" + Guid.NewGuid().ToString("N");
        var received = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var primary = new SingleInstanceService(instanceId);
        using var secondary = new SingleInstanceService(instanceId);

        Assert.True(primary.TryStartPrimary(arg => received.TrySetResult(arg)));
        Assert.False(secondary.TryStartPrimary(_ => { }));

        Assert.True(secondary.NotifyPrimaryInstance(null));

        string? result = await received.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Null(result);
    }
}
