namespace SynoDownloadStation.Models;

public sealed record ActiveDownloadTask(
    string Title,
    long TotalSizeBytes,
    long DownloadedBytes,
    long SpeedDownloadBytesPerSec,
    int? Seeders)
{
    public int ProgressPercent =>
        TotalSizeBytes > 0
            ? (int)Math.Clamp(Math.Round((double)DownloadedBytes * 100.0 / TotalSizeBytes), 0, 100)
            : 0;

    public TimeSpan? EstimatedTimeRemaining =>
        TotalSizeBytes > 0 && DownloadedBytes < TotalSizeBytes && SpeedDownloadBytesPerSec > 0
            ? TimeSpan.FromSeconds((double)(TotalSizeBytes - DownloadedBytes) / SpeedDownloadBytesPerSec)
            : null;
}
