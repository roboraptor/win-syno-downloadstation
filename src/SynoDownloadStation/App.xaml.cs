using System.Drawing;
using System.Windows;
using System.Windows.Threading;
using SynoDownloadStation.Services;

namespace SynoDownloadStation;

public partial class App : Application
{
    private const int AnimationFrameCount = 16;
    private static readonly TimeSpan AnimationFrameInterval = TimeSpan.FromMilliseconds(90);

    private SingleInstanceService? _singleInstanceService;
    private TrayIconService? _trayIconService;
    private DownloadStatusMonitor? _statusMonitor;
    private MainWindow? _mainWindow;

    private Icon? _idleIcon;
    private Icon? _disconnectedIcon;
    private Icon[]? _downloadingFrames;
    private DispatcherTimer? _animationTimer;
    private int _animationFrameIndex;
    private bool _isExiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceService = new SingleInstanceService();
        if (!_singleInstanceService.TryStartPrimary(OnSecondaryInstanceMessage))
        {
            _singleInstanceService.NotifyPrimaryInstance(e.Args.FirstOrDefault());
            _singleInstanceService.Dispose();
            _singleInstanceService = null;
            Shutdown(0);
            return;
        }

        _mainWindow = new MainWindow(e.Args);
        MainWindow = _mainWindow;

        _idleIcon = AppIconFactory.CreateTrayIcon(32, ForegroundArrowStyle.Idle);
        _disconnectedIcon = AppIconFactory.CreateTrayIcon(32, ForegroundArrowStyle.Disconnected);
        _downloadingFrames = AppIconFactory.CreateDownloadingAnimationFrames(32, AnimationFrameCount);

        Icon initialIcon = _mainWindow.CurrentSettings.HasConnectionConfig ? _idleIcon : _disconnectedIcon;
        string initialTooltip = _mainWindow.CurrentSettings.HasConnectionConfig
            ? "Synology Download Station"
            : "Synology Download Station — Není nastaveno";

        _trayIconService = new TrayIconService(initialIcon, initialTooltip, takeOwnership: false);
        _trayIconService.OpenRequested += (_, _) => _mainWindow.ShowFromTray();
        _trayIconService.SettingsRequested += (_, _) => _mainWindow.ShowFromTray(openSettings: true);
        _trayIconService.ExitRequested += (_, _) => ExitApplication();

        _animationTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = AnimationFrameInterval
        };
        _animationTimer.Tick += AnimationTimer_Tick;

        _statusMonitor = new DownloadStatusMonitor(() => _mainWindow.CurrentSettings);
        _statusMonitor.StatusChanged += StatusMonitor_StatusChanged;
        _mainWindow.SettingsUpdated += (_, _) => _statusMonitor?.TriggerImmediatePoll();
        _mainWindow.DownloadSubmitted += (_, _) => _statusMonitor?.TriggerImmediatePoll();
        _statusMonitor.Start();

        if (e.Args.Length > 0 && !string.IsNullOrWhiteSpace(e.Args[0]))
        {
            _mainWindow.ShowFromTray();
        }
    }

    private void StatusMonitor_StatusChanged(object? sender, DownloadStatusSnapshot snapshot)
    {
        Dispatcher.BeginInvoke(() => ApplyStatusSnapshot(snapshot));
    }

    private void ApplyStatusSnapshot(DownloadStatusSnapshot snapshot)
    {
        if (_isExiting || _trayIconService is null)
        {
            return;
        }

        _trayIconService.SetTooltip(DownloadStatusMonitor.FormatStatusTooltip(snapshot));
        _mainWindow?.UpdateDownloadStatus(snapshot);

        switch (snapshot.Status)
        {
            case TrayAppStatus.Downloading:
                if (_downloadingFrames is { Length: > 0 })
                {
                    _trayIconService.SetIcon(_downloadingFrames[_animationFrameIndex], takeOwnership: false);
                    if (_animationTimer is not null && !_animationTimer.IsEnabled)
                    {
                        _animationTimer.Start();
                    }
                }
                break;

            case TrayAppStatus.Idle:
                StopAnimation();
                if (_idleIcon is not null)
                {
                    _trayIconService.SetIcon(_idleIcon, takeOwnership: false);
                }
                break;

            case TrayAppStatus.Disconnected:
                StopAnimation();
                if (_disconnectedIcon is not null)
                {
                    _trayIconService.SetIcon(_disconnectedIcon, takeOwnership: false);
                }
                break;
        }
    }

    private void AnimationTimer_Tick(object? sender, EventArgs e)
    {
        if (_isExiting || _trayIconService is null || _downloadingFrames is not { Length: > 0 })
        {
            return;
        }

        _animationFrameIndex = (_animationFrameIndex + 1) % _downloadingFrames.Length;
        _trayIconService.SetIcon(_downloadingFrames[_animationFrameIndex], takeOwnership: false);
    }

    private void StopAnimation()
    {
        if (_animationTimer is not null && _animationTimer.IsEnabled)
        {
            _animationTimer.Stop();
        }

        _animationFrameIndex = 0;
    }

    private void OnSecondaryInstanceMessage(string? arg)
    {
        Dispatcher.Invoke(() =>
        {
            if (_isExiting || _mainWindow is null)
            {
                return;
            }

            _mainWindow.HandleExternalArgument(arg);
            _mainWindow.ShowFromTray();
        });
    }

    private void ExitApplication()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;

        _mainWindow?.PrepareForExit();
        CleanupTrayAndInstance();
        _mainWindow?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _isExiting = true;
        CleanupTrayAndInstance();
        base.OnExit(e);
    }

    private void CleanupTrayAndInstance()
    {
        if (_animationTimer is not null)
        {
            _animationTimer.Stop();
            _animationTimer.Tick -= AnimationTimer_Tick;
            _animationTimer = null;
        }

        if (_statusMonitor is not null)
        {
            _statusMonitor.StatusChanged -= StatusMonitor_StatusChanged;
            _statusMonitor.Dispose();
            _statusMonitor = null;
        }

        if (_trayIconService is not null)
        {
            _trayIconService.Dispose();
            _trayIconService = null;
        }

        _idleIcon?.Dispose();
        _idleIcon = null;

        _disconnectedIcon?.Dispose();
        _disconnectedIcon = null;

        if (_downloadingFrames is not null)
        {
            foreach (Icon frame in _downloadingFrames)
            {
                frame?.Dispose();
            }

            _downloadingFrames = null;
        }

        if (_singleInstanceService is not null)
        {
            _singleInstanceService.Dispose();
            _singleInstanceService = null;
        }
    }
}
