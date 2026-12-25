using System.Globalization;
using System.Text;
using SynoDownloadStation.Models;

namespace SynoDownloadStation.Services;

public enum TrayAppStatus
{
    Disconnected,
    Idle,
    Downloading
}

public sealed record DownloadStatusSnapshot(
    TrayAppStatus Status,
    int ActiveDownloadCount,
    string? ErrorMessage = null,
    IReadOnlyList<ActiveDownloadTask>? ActiveTasks = null);

public sealed record ActiveDownloadDisplayItem(
    string Title,
    string ProgressText,
    string? SeedersText,
    string EtaText,
    double ProgressValue);

public sealed record ActiveDownloadsDisplayState(
    string HeaderText,
    string? EmptyStateMessage,
    IReadOnlyList<ActiveDownloadDisplayItem> Items);

public sealed class DownloadStatusMonitor : IDisposable
{
    private const string HeaderText = "Synology Download Station";
    private const int DefaultShortTitleLength = 20;

    private readonly Func<CancellationToken, Task<DownloadStatusSnapshot>> _pollFunc;
    private readonly TimeSpan _downloadingInterval;
    private readonly TimeSpan _idleInterval;
    private readonly TimeSpan _disconnectedInterval;
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private readonly object _clientLock = new();

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private SynologyDownloadStationClient? _pollerClient;
    private string? _lastClientKey;
    private bool _disposed;

    public DownloadStatusSnapshot CurrentSnapshot { get; private set; } =
        new(TrayAppStatus.Disconnected, 0);

    public event EventHandler<DownloadStatusSnapshot>? StatusChanged;

    public DownloadStatusMonitor(
        Func<AppSettings> settingsProvider,
        TimeSpan? downloadingInterval = null,
        TimeSpan? idleInterval = null,
        TimeSpan? disconnectedInterval = null)
    {
        ArgumentNullException.ThrowIfNull(settingsProvider);

        _downloadingInterval = downloadingInterval ?? TimeSpan.FromSeconds(5);
        _idleInterval = idleInterval ?? TimeSpan.FromSeconds(15);
        _disconnectedInterval = disconnectedInterval ?? TimeSpan.FromSeconds(20);
        _pollFunc = ct => PollSynologyAsync(settingsProvider, ct);
    }

    public DownloadStatusMonitor(
        Func<CancellationToken, Task<DownloadStatusSnapshot>> pollFunc,
        TimeSpan downloadingInterval,
        TimeSpan idleInterval,
        TimeSpan disconnectedInterval)
    {
        _pollFunc = pollFunc ?? throw new ArgumentNullException(nameof(pollFunc));
        _downloadingInterval = downloadingInterval;
        _idleInterval = idleInterval;
        _disconnectedInterval = disconnectedInterval;
    }

    public static string ShortenTitle(string? title, int maxLength = DefaultShortTitleLength)
    {
        if (maxLength <= 0)
        {
            return string.Empty;
        }

        string trimmed = title?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            trimmed = "Soubor";
        }

        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        return maxLength == 1 ? "…" : trimmed[..(maxLength - 1)] + "…";
    }

    public static string FormatEta(TimeSpan? eta)
    {
        if (eta is null)
        {
            return "--";
        }

        TimeSpan value = eta.Value;
        if (value.TotalSeconds < 60)
        {
            return $"{Math.Max(1, (int)Math.Ceiling(value.TotalSeconds))}s";
        }

        if (value.TotalMinutes < 60)
        {
            return $"{(int)value.TotalMinutes}m";
        }

        if (value.TotalHours < 24)
        {
            int hours = (int)value.TotalHours;
            int minutes = value.Minutes;
            return minutes > 0 ? $"{hours}h {minutes}m" : $"{hours}h";
        }

        if (value.TotalDays < 100)
        {
            int days = (int)value.TotalDays;
            int hours = value.Hours;
            return hours > 0 ? $"{days}d {hours}h" : $"{days}d";
        }

        return ">99d";
    }

    public static string FormatTaskLine(ActiveDownloadTask task)
    {
        ArgumentNullException.ThrowIfNull(task);

        string name = ShortenTitle(task.Title, DefaultShortTitleLength);
        string percent = $"{task.ProgressPercent.ToString("0.0", CultureInfo.InvariantCulture)}%";
        string eta = FormatEta(task.EstimatedTimeRemaining);

        return task.Seeders.HasValue
            ? $"{name} {percent} S:{task.Seeders.Value} {eta}"
            : $"{name} {percent} {eta}";
    }

    public static ActiveDownloadsDisplayState BuildWindowDisplayState(DownloadStatusSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        switch (snapshot.Status)
        {
            case TrayAppStatus.Downloading:
                if (snapshot.ActiveTasks is { Count: > 0 } tasks)
                {
                    var items = tasks
                        .Select(task => new ActiveDownloadDisplayItem(
                            Title: task.Title,
                            ProgressText: $"{task.ProgressPercent.ToString("0.0", CultureInfo.InvariantCulture)}%",
                            SeedersText: task.Seeders.HasValue ? $"S:{task.Seeders.Value}" : null,
                            EtaText: FormatEta(task.EstimatedTimeRemaining),
                            ProgressValue: task.ProgressPercent))
                        .ToList();

                    return new ActiveDownloadsDisplayState($"Aktuálně stahované ({items.Count})", null, items);
                }

                return new ActiveDownloadsDisplayState(
                    $"Aktuálně stahované ({snapshot.ActiveDownloadCount})",
                    "Načítám podrobnosti stahování...",
                    Array.Empty<ActiveDownloadDisplayItem>());

            case TrayAppStatus.Idle:
                return new ActiveDownloadsDisplayState(
                    "Aktuálně stahované",
                    "Aktuálně neprobíhá žádné stahování.",
                    Array.Empty<ActiveDownloadDisplayItem>());

            default:
                string message = string.Equals(snapshot.ErrorMessage, "Není nastaveno", StringComparison.Ordinal)
                    ? "Nejprve nastavte připojení k Synology NAS."
                    : "Nepřipojeno k Synology NAS.";
                return new ActiveDownloadsDisplayState(
                    "Aktuálně stahované",
                    message,
                    Array.Empty<ActiveDownloadDisplayItem>());
        }
    }

    public static string FormatStatusTooltip(DownloadStatusSnapshot snapshot)
    {
        string raw = snapshot.Status switch
        {
            TrayAppStatus.Disconnected => string.Equals(snapshot.ErrorMessage, "Není nastaveno", StringComparison.Ordinal)
                ? $"{HeaderText} — Není nastaveno"
                : $"{HeaderText} — Nepřipojeno",
            TrayAppStatus.Idle => $"{HeaderText} — Vše dokončeno",
            TrayAppStatus.Downloading => FormatDownloadingTooltip(snapshot),
            _ => HeaderText
        };

        return TrayIconService.FormatTooltip(raw);
    }

    private static string FormatDownloadingTooltip(DownloadStatusSnapshot snapshot)
    {
        if (snapshot.ActiveTasks is not { Count: > 0 } tasks)
        {
            return snapshot.ActiveDownloadCount switch
            {
                1 => $"{HeaderText} — Probíhá 1 stahování",
                >= 2 and <= 4 => $"{HeaderText} — Probíhají {snapshot.ActiveDownloadCount} stahování",
                _ => $"{HeaderText} — Probíhá {snapshot.ActiveDownloadCount} stahování"
            };
        }

        var builder = new StringBuilder(HeaderText);
        int maxLen = TrayIconService.MaxTooltipLength;
        int included = 0;

        for (int i = 0; i < tasks.Count; i++)
        {
            string line = "\n" + FormatTaskLine(tasks[i]);
            int remainingAfterThis = tasks.Count - (i + 1);
            string overflowIfStoppedHere = remainingAfterThis > 0
                ? "\n" + FormatOverflowLine(remainingAfterThis)
                : string.Empty;

            if (builder.Length + line.Length + overflowIfStoppedHere.Length <= maxLen)
            {
                builder.Append(line);
                included++;
            }
            else
            {
                int remaining = tasks.Count - included;
                string overflow = "\n" + FormatOverflowLine(remaining);
                if (builder.Length + overflow.Length <= maxLen)
                {
                    builder.Append(overflow);
                }

                break;
            }
        }

        return builder.ToString();
    }

    private static string FormatOverflowLine(int remainingCount)
    {
        return remainingCount switch
        {
            >= 1 and <= 4 => $"+{remainingCount} další",
            _ => $"+{remainingCount} dalších"
        };
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_loopTask is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public void TriggerImmediatePoll()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (_wakeSignal.CurrentCount == 0)
            {
                _wakeSignal.Release();
            }
        }
        catch (SemaphoreFullException)
        {
            // Already signaled.
        }
        catch (ObjectDisposedException)
        {
            // Shutting down.
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            DownloadStatusSnapshot snapshot;
            try
            {
                snapshot = await _pollFunc(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                snapshot = new DownloadStatusSnapshot(TrayAppStatus.Disconnected, 0, ex.Message);
            }

            CurrentSnapshot = snapshot;
            StatusChanged?.Invoke(this, snapshot);

            TimeSpan delay = snapshot.Status switch
            {
                TrayAppStatus.Downloading => _downloadingInterval,
                TrayAppStatus.Idle => _idleInterval,
                _ => _disconnectedInterval
            };

            try
            {
                await _wakeSignal.WaitAsync(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
        }
    }

    private async Task<DownloadStatusSnapshot> PollSynologyAsync(Func<AppSettings> settingsProvider, CancellationToken ct)
    {
        AppSettings settings = settingsProvider();
        if (!settings.HasConnectionConfig)
        {
            ResetPollerClient();
            return new DownloadStatusSnapshot(TrayAppStatus.Disconnected, 0, "Není nastaveno");
        }

        string clientKey = $"{settings.ServerUrl}\n{settings.Username}\n{settings.EncryptedPassword}\n{settings.IgnoreSslErrors}";
        SynologyDownloadStationClient client;
        try
        {
            client = GetOrCreatePollerClient(settings, clientKey);
            IReadOnlyList<ActiveDownloadTask> activeTasks = await client.GetActiveDownloadsAsync(ct).ConfigureAwait(false);
            return activeTasks.Count > 0
                ? new DownloadStatusSnapshot(TrayAppStatus.Downloading, activeTasks.Count, ActiveTasks: activeTasks)
                : new DownloadStatusSnapshot(TrayAppStatus.Idle, 0);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ResetPollerClient();
            return new DownloadStatusSnapshot(TrayAppStatus.Disconnected, 0, ex.Message);
        }
    }

    private SynologyDownloadStationClient GetOrCreatePollerClient(AppSettings settings, string clientKey)
    {
        lock (_clientLock)
        {
            if (_pollerClient is not null && string.Equals(_lastClientKey, clientKey, StringComparison.Ordinal))
            {
                return _pollerClient;
            }

            _pollerClient?.Dispose();
            string password = SecretProtector.Unprotect(settings.EncryptedPassword);
            _pollerClient = new SynologyDownloadStationClient(
                settings.ServerUrl,
                settings.Username,
                password,
                settings.IgnoreSslErrors);
            _lastClientKey = clientKey;
            return _pollerClient;
        }
    }

    private void ResetPollerClient()
    {
        lock (_clientLock)
        {
            _pollerClient?.Dispose();
            _pollerClient = null;
            _lastClientKey = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_cts is not null)
        {
            _cts.Cancel();
            _cts.Dispose();
            _cts = null;
        }

        ResetPollerClient();
        _wakeSignal.Dispose();
    }
}
