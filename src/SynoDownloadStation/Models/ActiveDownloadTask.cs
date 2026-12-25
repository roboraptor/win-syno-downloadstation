namespace SynoDownloadStation.Models;

public sealed record ActiveDownloadTask(
    string Title,
    long TotalSizeBytes,
    long DownloadedBytes,
    long SpeedDownloadBytesPerSec,
    int? Seeders)
{
    public double ProgressPercent
    {
        get
        {
            if (TotalSizeBytes <= 0 || DownloadedBytes <= 0)
            {
                return 0.0;
            }

            if (DownloadedBytes >= TotalSizeBytes)
            {
                return 100.0;
            }

            decimal raw = (decimal)DownloadedBytes * 100m / TotalSizeBytes;
            decimal floored = Math.Floor(raw * 10m) / 10m;
            return (double)Math.Clamp(floored, 0m, 99.9m);
        }
    }

    public TimeSpan? EstimatedTimeRemaining =>
        TotalSizeBytes > 0 && DownloadedBytes < TotalSizeBytes && SpeedDownloadBytesPerSec > 0
            ? TimeSpan.FromSeconds((double)(TotalSizeBytes - DownloadedBytes) / SpeedDownloadBytesPerSec)
            : null;
}
