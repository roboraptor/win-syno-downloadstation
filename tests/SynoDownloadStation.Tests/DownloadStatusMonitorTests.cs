using SynoDownloadStation.Models;
using SynoDownloadStation.Services;
using Xunit;

namespace SynoDownloadStation.Tests;

public class DownloadStatusMonitorTests
{
    [Theory]
    [InlineData(null, "Soubor")]
    [InlineData("", "Soubor")]
    [InlineData("Ubuntu", "Ubuntu")]
    [InlineData("12345678901234567890", "12345678901234567890")]
    [InlineData("123456789012345678901", "1234567890123456789…")]
    [InlineData("Ubuntu-24.04-desktop.iso", "Ubuntu-24.04-deskto…")]
    public void ShortenTitle_CapsAt20Characters(string? input, string expected)
    {
        string result = DownloadStatusMonitor.ShortenTitle(input);

        Assert.Equal(expected, result);
        Assert.True(result.Length <= 20);
    }

    [Fact]
    public void FormatEta_FormatsAllRanges()
    {
        Assert.Equal("--", DownloadStatusMonitor.FormatEta(null));
        Assert.Equal("45s", DownloadStatusMonitor.FormatEta(TimeSpan.FromSeconds(44.2)));
        Assert.Equal("12m", DownloadStatusMonitor.FormatEta(TimeSpan.FromMinutes(12.8)));
        Assert.Equal("2h", DownloadStatusMonitor.FormatEta(TimeSpan.FromHours(2)));
        Assert.Equal("2h 15m", DownloadStatusMonitor.FormatEta(TimeSpan.FromMinutes(135)));
        Assert.Equal("3d 4h", DownloadStatusMonitor.FormatEta(TimeSpan.FromHours(76)));
        Assert.Equal(">99d", DownloadStatusMonitor.FormatEta(TimeSpan.FromDays(120)));
    }

    [Fact]
    public void FormatTaskLine_IncludesSeedersWhenAvailable()
    {
        var btTask = new ActiveDownloadTask("Ubuntu-24.04-desktop.iso", 1000, 450, 10, 12);
        var httpTask = new ActiveDownloadTask("Archive.zip", 1000, 500, 0, null);

        Assert.Equal("Ubuntu-24.04-deskto… 45% S:12 55s", DownloadStatusMonitor.FormatTaskLine(btTask));
        Assert.Equal("Archive.zip 50% --", DownloadStatusMonitor.FormatTaskLine(httpTask));
    }

    [Fact]
    public void FormatStatusTooltip_WithMultipleTasks_BuildsMultilineWithin127Chars()
    {
        var single = new List<ActiveDownloadTask>
        {
            new("Ubuntu-24.04.iso", 1000, 450, 10, 12)
        };
        string singleTooltip = DownloadStatusMonitor.FormatStatusTooltip(
            new DownloadStatusSnapshot(TrayAppStatus.Downloading, 1, ActiveTasks: single));
        Assert.Equal("Synology Download Station\nUbuntu-24.04.iso 45% S:12 55s", singleTooltip);
        Assert.True(singleTooltip.Length <= TrayIconService.MaxTooltipLength);

        var many = Enumerable.Range(1, 6)
            .Select(i => new ActiveDownloadTask($"Torrent_{i}_LongName.iso", 1000, 300, 5, 8))
            .ToList();
        string manyTooltip = DownloadStatusMonitor.FormatStatusTooltip(
            new DownloadStatusSnapshot(TrayAppStatus.Downloading, many.Count, ActiveTasks: many));

        Assert.True(manyTooltip.Length <= TrayIconService.MaxTooltipLength);
        Assert.StartsWith("Synology Download Station\n", manyTooltip);
        Assert.Contains("\n+", manyTooltip);
        Assert.Contains("další", manyTooltip);
    }

    [Theory]
    [InlineData(TrayAppStatus.Disconnected, 0, "Není nastaveno", "Není nastaveno")]
    [InlineData(TrayAppStatus.Disconnected, 0, "Timeout", "Nepřipojeno")]
    [InlineData(TrayAppStatus.Idle, 0, null, "Vše dokončeno")]
    [InlineData(TrayAppStatus.Downloading, 1, null, "Probíhá 1 stahování")]
    [InlineData(TrayAppStatus.Downloading, 2, null, "Probíhají 2 stahování")]
    [InlineData(TrayAppStatus.Downloading, 4, null, "Probíhají 4 stahování")]
    [InlineData(TrayAppStatus.Downloading, 5, null, "Probíhá 5 stahování")]
    public void FormatStatusTooltip_FormatsCzechMessages(
        TrayAppStatus status,
        int count,
        string? error,
        string expectedSubstring)
    {
        var snapshot = new DownloadStatusSnapshot(status, count, error);

        string tooltip = DownloadStatusMonitor.FormatStatusTooltip(snapshot);

        Assert.Contains(expectedSubstring, tooltip);
        Assert.True(tooltip.Length <= TrayIconService.MaxTooltipLength);
    }

    [Fact]
    public async Task StartAndTriggerImmediatePoll_ReportsStateTransitions()
    {
        var sequence = new Queue<DownloadStatusSnapshot>(new[]
        {
            new DownloadStatusSnapshot(TrayAppStatus.Disconnected, 0, "Nelze se připojit"),
            new DownloadStatusSnapshot(TrayAppStatus.Downloading, 2),
            new DownloadStatusSnapshot(TrayAppStatus.Idle, 0)
        });

        var received = new List<TrayAppStatus>();
        var allReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var monitor = new DownloadStatusMonitor(
            _ => Task.FromResult(sequence.Count > 0 ? sequence.Dequeue() : new DownloadStatusSnapshot(TrayAppStatus.Idle, 0)),
            downloadingInterval: TimeSpan.FromSeconds(10),
            idleInterval: TimeSpan.FromSeconds(10),
            disconnectedInterval: TimeSpan.FromSeconds(10));

        monitor.StatusChanged += (_, snapshot) =>
        {
            lock (received)
            {
                received.Add(snapshot.Status);
                if (received.Count == 3)
                {
                    allReceived.TrySetResult();
                }
            }
        };

        monitor.Start();

        await Task.Delay(50);
        monitor.TriggerImmediatePoll();
        await Task.Delay(50);
        monitor.TriggerImmediatePoll();

        await allReceived.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(new[] { TrayAppStatus.Disconnected, TrayAppStatus.Downloading, TrayAppStatus.Idle }, received);
    }
}
