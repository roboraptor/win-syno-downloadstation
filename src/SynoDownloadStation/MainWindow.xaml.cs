using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using SynoDownloadStation.Models;
using SynoDownloadStation.Services;

namespace SynoDownloadStation;

public partial class MainWindow : Window
{
    private static readonly SolidColorBrush DropIdleBackground = CreateFrozenBrush("#F8FAFC");
    private static readonly SolidColorBrush DropIdleBorder = CreateFrozenBrush("#B0BEC5");
    private static readonly SolidColorBrush DropActiveBackground = CreateFrozenBrush("#EBF5FF");
    private static readonly SolidColorBrush DropActiveBorder = CreateFrozenBrush("#0067C0");

    private static readonly SolidColorBrush InfoBackground = CreateFrozenBrush("#EFF6FF");
    private static readonly SolidColorBrush InfoBorder = CreateFrozenBrush("#BFDBFE");
    private static readonly SolidColorBrush InfoForeground = CreateFrozenBrush("#1E40AF");

    private static readonly SolidColorBrush SuccessBackground = CreateFrozenBrush("#ECFDF5");
    private static readonly SolidColorBrush SuccessBorder = CreateFrozenBrush("#A7F3D0");
    private static readonly SolidColorBrush SuccessForeground = CreateFrozenBrush("#065F46");

    private static readonly SolidColorBrush ErrorBackground = CreateFrozenBrush("#FEF2F2");
    private static readonly SolidColorBrush ErrorBorder = CreateFrozenBrush("#FECACA");
    private static readonly SolidColorBrush ErrorForeground = CreateFrozenBrush("#991B1B");

    private readonly SettingsStore _settingsStore = new();
    private readonly ObservableCollection<string> _favoriteDestinations = new();
    private AppSettings _settings;
    private SynologyDownloadStationClient? _client;
    private string? _selectedTorrentPath;
    private DownloadStatusSnapshot _latestStatusSnapshot = new(TrayAppStatus.Disconnected, 0, "Není nastaveno");
    private bool _isBusy;
    private bool _allowClose;

    public AppSettings CurrentSettings => _settings;
    public event EventHandler? SettingsUpdated;
    public event EventHandler? DownloadSubmitted;

    public MainWindow(string[]? startupArgs = null)
    {
        InitializeComponent();
        Icon = AppIconFactory.CreateWindowIconSource(64);
        FavoritesListBox.ItemsSource = _favoriteDestinations;

        _settings = _settingsStore.Load();
        PopulateSettingsUi(_settings);
        RefreshActiveDownloadsSection();
        RefreshDestinationOptions(DestinationManager.ResolveInitialDestination(_settings));
        UpdateHeaderSubtitle();

        if (!_settings.HasConnectionConfig)
        {
            SetSettingsExpanded(true);
        }

        ApplyStartupArguments(startupArgs);
    }

    public void PrepareForExit()
    {
        _allowClose = true;
    }

    public void ShowFromTray(bool openSettings = false)
    {
        if (openSettings)
        {
            SetSettingsExpanded(true);
        }

        if (!IsVisible)
        {
            RefreshDestinationOptions();
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        // Brief Topmost toggle ensures the window reliably comes to foreground on Windows.
        Topmost = true;
        Topmost = false;
        Activate();

        if (SettingsCard.Visibility != Visibility.Visible && _settings.HasConnectionConfig)
        {
            UrlTextBox.Focus();
        }
    }

    public void HandleExternalArgument(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return;
        }

        ApplyStartupArguments(new[] { arg });
    }

    private void HideToTray()
    {
        Hide();
        WindowState = WindowState.Normal;
    }

    private void ApplyStartupArguments(string[]? args)
    {
        if (args is null || args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
        {
            return;
        }

        string arg = args[0].Trim();
        if (File.Exists(arg) && string.Equals(Path.GetExtension(arg), ".torrent", StringComparison.OrdinalIgnoreCase))
        {
            SetSelectedTorrentFile(arg);
        }
        else if (UrlHelper.IsValidDownloadUrl(arg))
        {
            UrlTextBox.Text = arg;
        }
    }

    public void UpdateDownloadStatus(DownloadStatusSnapshot snapshot)
    {
        _latestStatusSnapshot = snapshot;
        RefreshActiveDownloadsSection();
    }

    private void RefreshActiveDownloadsSection()
    {
        if (!_settings.ShowActiveDownloadsInWindow)
        {
            ActiveDownloadsSection.Visibility = Visibility.Collapsed;
            return;
        }

        ActiveDownloadsDisplayState state = DownloadStatusMonitor.BuildWindowDisplayState(_latestStatusSnapshot);
        ActiveDownloadsHeaderText.Text = state.HeaderText;

        if (state.Items.Count > 0)
        {
            ActiveDownloadsEmptyText.Visibility = Visibility.Collapsed;
            ActiveDownloadsItemsControl.ItemsSource = state.Items;
            ActiveDownloadsScrollViewer.Visibility = Visibility.Visible;
        }
        else
        {
            ActiveDownloadsItemsControl.ItemsSource = null;
            ActiveDownloadsScrollViewer.Visibility = Visibility.Collapsed;
            ActiveDownloadsEmptyText.Text = state.EmptyStateMessage ?? string.Empty;
            ActiveDownloadsEmptyText.Visibility = Visibility.Visible;
        }

        ActiveDownloadsSection.Visibility = Visibility.Visible;
    }

    private void PopulateSettingsUi(AppSettings settings)
    {
        ServerUrlTextBox.Text = settings.ServerUrl;
        UsernameTextBox.Text = settings.Username;
        PasswordInput.Password = SecretProtector.Unprotect(settings.EncryptedPassword);
        IgnoreSslCheckBox.IsChecked = settings.IgnoreSslErrors;
        ShowActiveDownloadsCheckBox.IsChecked = settings.ShowActiveDownloadsInWindow;

        _favoriteDestinations.Clear();
        foreach (string fav in DestinationManager.NormalizeFavorites(settings.FavoriteDestinations))
        {
            _favoriteDestinations.Add(fav);
        }

        UpdateEmptyFavoritesHint();
    }

    private void UpdateEmptyFavoritesHint()
    {
        EmptyFavoritesHint.Visibility = _favoriteDestinations.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RefreshDestinationOptions(string? preferredPath = null)
    {
        string targetPath = preferredPath is not null
            ? DestinationManager.NormalizePath(preferredPath)
            : DestinationManager.ResolveSubmittedDestination(
                DestinationComboBox.Text,
                DestinationComboBox.SelectedItem as DestinationOption);

        if (preferredPath is null && string.IsNullOrEmpty(targetPath) && string.IsNullOrWhiteSpace(DestinationComboBox.Text))
        {
            targetPath = DestinationManager.ResolveInitialDestination(_settings);
        }

        List<DestinationOption> options = DestinationManager.BuildQuickOptions(_settings);
        DestinationComboBox.ItemsSource = options;

        DestinationOption? match = options.FirstOrDefault(o =>
            string.Equals(o.Path, targetPath, StringComparison.OrdinalIgnoreCase));

        if (match is not null)
        {
            DestinationComboBox.SelectedItem = match;
            DestinationComboBox.Text = match.InputText;
        }
        else
        {
            DestinationComboBox.SelectedItem = null;
            DestinationComboBox.Text = targetPath;
        }
    }

    private void UpdateHeaderSubtitle()
    {
        if (_settings.HasConnectionConfig)
        {
            HeaderSubtitleText.Text = $"NAS: {_settings.ServerUrl} ({_settings.Username})";
        }
        else
        {
            HeaderSubtitleText.Text = "Nejprve nastavte připojení k NAS";
        }
    }

    private void SetSettingsExpanded(bool expanded)
    {
        SettingsCard.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ToggleSettingsButton.Content = expanded ? "Skrýt nastavení" : "Nastavení";
    }

    private void SetBusy(bool busy)
    {
        _isBusy = busy;
        StartDownloadButton.IsEnabled = !busy;
        TestAndSaveButton.IsEnabled = !busy;
        SaveOnlyButton.IsEnabled = !busy;
        BrowseFileButton.IsEnabled = !busy;
        ClearFileButton.IsEnabled = !busy;
        PasteButton.IsEnabled = !busy;
        ToggleSettingsButton.IsEnabled = !busy;
        UrlTextBox.IsEnabled = !busy;
        DestinationComboBox.IsEnabled = !busy;
        BrowseNasDestinationButton.IsEnabled = !busy;
        AddFavoriteButton.IsEnabled = !busy;
        BrowseFavoriteNasButton.IsEnabled = !busy;
        NewFavoriteTextBox.IsEnabled = !busy;
        Cursor = busy ? Cursors.Wait : Cursors.Arrow;
    }

    private void ShowStatus(string message, StatusKind kind)
    {
        StatusText.Text = message;
        (StatusBanner.Background, StatusBanner.BorderBrush, StatusText.Foreground) = kind switch
        {
            StatusKind.Success => (SuccessBackground, SuccessBorder, SuccessForeground),
            StatusKind.Error => (ErrorBackground, ErrorBorder, ErrorForeground),
            _ => (InfoBackground, InfoBorder, InfoForeground)
        };
        StatusBanner.Visibility = Visibility.Visible;
    }

    private bool TryBuildAndSaveSettings(out AppSettings settings, out string plainPassword)
    {
        settings = new AppSettings();
        plainPassword = PasswordInput.Password;

        string normalizedUrl;
        try
        {
            normalizedUrl = UrlHelper.NormalizeServerUrl(ServerUrlTextBox.Text);
        }
        catch (ArgumentException ex)
        {
            ShowStatus(ex.Message, StatusKind.Error);
            ServerUrlTextBox.Focus();
            return false;
        }

        string username = UsernameTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(username))
        {
            ShowStatus("Zadejte uživatelské jméno pro přihlášení k Synology.", StatusKind.Error);
            UsernameTextBox.Focus();
            return false;
        }

        var normalizedFavorites = DestinationManager.NormalizeFavorites(_favoriteDestinations);
        var prunedRecents = DestinationManager.PruneRecents(_settings.RecentCustomDestinations, normalizedFavorites);

        settings = new AppSettings
        {
            ServerUrl = normalizedUrl,
            Username = username,
            EncryptedPassword = SecretProtector.Protect(plainPassword),
            DefaultDestination = DestinationManager.NormalizePath(_settings.DefaultDestination),
            IgnoreSslErrors = IgnoreSslCheckBox.IsChecked == true,
            ShowActiveDownloadsInWindow = ShowActiveDownloadsCheckBox.IsChecked == true,
            FavoriteDestinations = normalizedFavorites,
            RecentCustomDestinations = prunedRecents,
            LastSelectedDestination = DestinationManager.NormalizePath(_settings.LastSelectedDestination)
        };

        try
        {
            _settingsStore.Save(settings);
        }
        catch (Exception ex)
        {
            ShowStatus($"Nepodařilo se uložit nastavení: {ex.Message}", StatusKind.Error);
            return false;
        }

        ServerUrlTextBox.Text = normalizedUrl;
        _settings = settings;
        _favoriteDestinations.Clear();
        foreach (string fav in normalizedFavorites)
        {
            _favoriteDestinations.Add(fav);
        }
        UpdateEmptyFavoritesHint();
        RefreshActiveDownloadsSection();
        RefreshDestinationOptions();
        ResetClient();
        UpdateHeaderSubtitle();
        SettingsUpdated?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private SynologyDownloadStationClient GetOrCreateClient()
    {
        if (_client is not null)
        {
            return _client;
        }

        string password = SecretProtector.Unprotect(_settings.EncryptedPassword);
        _client = new SynologyDownloadStationClient(
            _settings.ServerUrl,
            _settings.Username,
            password,
            _settings.IgnoreSslErrors);
        return _client;
    }

    private void ResetClient()
    {
        if (_client is not null)
        {
            _client.Dispose();
            _client = null;
        }
    }

    private void SetSelectedTorrentFile(string filePath)
    {
        _selectedTorrentPath = filePath;
        SelectedFileNameText.Text = Path.GetFileName(filePath);
        SelectedFileNameText.ToolTip = filePath;
        DropZonePlaceholder.Visibility = Visibility.Collapsed;
        SelectedFilePanel.Visibility = Visibility.Visible;
    }

    private void ClearSelectedTorrentFile()
    {
        _selectedTorrentPath = null;
        SelectedFileNameText.Text = string.Empty;
        SelectedFileNameText.ToolTip = null;
        SelectedFilePanel.Visibility = Visibility.Collapsed;
        DropZonePlaceholder.Visibility = Visibility.Visible;
    }

    private void OpenTorrentFileDialog()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Vyberte .torrent soubor",
            Filter = "Torrent soubory (*.torrent)|*.torrent|Všechny soubory (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) == true)
        {
            SetSelectedTorrentFile(dialog.FileName);
        }
    }

    private void ToggleSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SetSettingsExpanded(SettingsCard.Visibility != Visibility.Visible);
    }

    private void SaveOnlyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        if (TryBuildAndSaveSettings(out _, out _))
        {
            ShowStatus("Nastavení bylo uloženo.", StatusKind.Success);
        }
    }

    private async void TestAndSaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        if (!TryBuildAndSaveSettings(out _, out _))
        {
            return;
        }

        SetBusy(true);
        ShowStatus("Testuji připojení k Synology NAS...", StatusKind.Info);

        try
        {
            SynologyDownloadStationClient client = GetOrCreateClient();
            string result = await client.TestConnectionAsync();
            SetSettingsExpanded(false);
            ShowStatus($"{result}. Nastavení bylo uloženo.", StatusKind.Success);
        }
        catch (Exception ex)
        {
            ResetClient();
            ShowStatus(ex.Message, StatusKind.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void PasteButton_Click(object sender, RoutedEventArgs e)
    {
        if (Clipboard.ContainsText())
        {
            UrlTextBox.Text = Clipboard.GetText().Trim();
            UrlTextBox.Focus();
            UrlTextBox.CaretIndex = UrlTextBox.Text.Length;
        }
    }

    private void BrowseFileButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenTorrentFileDialog();
    }

    private void DropZone_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isBusy || e.OriginalSource is FrameworkElement element && element == ClearFileButton)
        {
            return;
        }

        OpenTorrentFileDialog();
    }

    private void ClearFileButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ClearSelectedTorrentFile();
    }

    private void UrlTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !_isBusy)
        {
            e.Handled = true;
            StartDownloadButton_Click(sender, e);
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (TryGetDroppedTorrentPath(e.Data, out _))
        {
            e.Effects = DragDropEffects.Copy;
            DropZoneBorder.Background = DropActiveBackground;
            DropZoneBorder.BorderBrush = DropActiveBorder;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        ResetDropZoneVisual();
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        ResetDropZoneVisual();

        if (TryGetDroppedTorrentPath(e.Data, out string? torrentPath) && torrentPath is not null)
        {
            SetSelectedTorrentFile(torrentPath);
            ShowStatus($"Připraven soubor: {Path.GetFileName(torrentPath)}", StatusKind.Info);
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.UnicodeText))
        {
            string? droppedText = e.Data.GetData(DataFormats.UnicodeText) as string;
            if (!string.IsNullOrWhiteSpace(droppedText) && UrlHelper.IsValidDownloadUrl(droppedText))
            {
                UrlTextBox.Text = droppedText.Trim();
                e.Handled = true;
            }
        }
    }

    private void ResetDropZoneVisual()
    {
        DropZoneBorder.Background = DropIdleBackground;
        DropZoneBorder.BorderBrush = DropIdleBorder;
    }

    private static bool TryGetDroppedTorrentPath(IDataObject data, out string? torrentPath)
    {
        torrentPath = null;
        if (!data.GetDataPresent(DataFormats.FileDrop))
        {
            return false;
        }

        if (data.GetData(DataFormats.FileDrop) is not string[] files)
        {
            return false;
        }

        foreach (string file in files)
        {
            if (File.Exists(file) && string.Equals(Path.GetExtension(file), ".torrent", StringComparison.OrdinalIgnoreCase))
            {
                torrentPath = file;
                return true;
            }
        }

        return false;
    }

    private void AddFavoritePath(string? rawPath)
    {
        string normalized = DestinationManager.NormalizePath(rawPath);
        if (string.IsNullOrEmpty(normalized))
        {
            ShowStatus("Zadejte cestu složky na Synology (např. downloads nebo video/filmy).", StatusKind.Error);
            NewFavoriteTextBox.Focus();
            return;
        }

        bool exists = _favoriteDestinations.Any(f => string.Equals(f, normalized, StringComparison.OrdinalIgnoreCase));
        if (!exists)
        {
            _favoriteDestinations.Add(normalized);
            UpdateEmptyFavoritesHint();
            ShowStatus($"Přidána oblíbená složka: {normalized}. Pro trvalé uložení klikněte na „Uložit“.", StatusKind.Info);
        }
        else
        {
            ShowStatus($"Složka „{normalized}“ už v oblíbených je.", StatusKind.Info);
        }

        NewFavoriteTextBox.Clear();
    }

    private void AddFavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        AddFavoritePath(NewFavoriteTextBox.Text);
    }

    private void NewFavoriteTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            AddFavoritePath(NewFavoriteTextBox.Text);
        }
    }

    private void RemoveFavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
        {
            _favoriteDestinations.Remove(path);
            UpdateEmptyFavoritesHint();
        }
    }

    private SynologyDownloadStationClient? CreateTempClientFromSettingsInputs(out string? errorMessage)
    {
        errorMessage = null;
        string rawUrl = ServerUrlTextBox.Text;
        string username = UsernameTextBox.Text.Trim();
        string password = PasswordInput.Password;
        bool ignoreSsl = IgnoreSslCheckBox.IsChecked == true;

        if (string.IsNullOrWhiteSpace(rawUrl) || string.IsNullOrWhiteSpace(username))
        {
            errorMessage = "Nejprve vyplňte adresu NAS a uživatelské jméno.";
            return null;
        }

        try
        {
            string normalizedUrl = UrlHelper.NormalizeServerUrl(rawUrl);
            return new SynologyDownloadStationClient(normalizedUrl, username, password, ignoreSsl);
        }
        catch (ArgumentException ex)
        {
            errorMessage = ex.Message;
            return null;
        }
    }

    private void BrowseFavoriteNasButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        string? initialPath = DestinationManager.NormalizePath(NewFavoriteTextBox.Text);
        using SynologyDownloadStationClient? tempClient = CreateTempClientFromSettingsInputs(out string? error);
        if (tempClient is null)
        {
            ShowStatus(error ?? "Nejprve vyplňte připojení k NAS.", StatusKind.Error);
            return;
        }

        var picker = new NasFolderPickerWindow(tempClient, initialPath)
        {
            Owner = this
        };

        if (picker.ShowDialog() == true && !string.IsNullOrEmpty(picker.SelectedFolderPath))
        {
            AddFavoritePath(picker.SelectedFolderPath);
        }
    }

    private void BrowseNasDestinationButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        if (!_settings.HasConnectionConfig)
        {
            SetSettingsExpanded(true);
            ShowStatus("Nejprve vyplňte a uložte připojení k Synology NAS.", StatusKind.Error);
            ServerUrlTextBox.Focus();
            return;
        }

        string currentDest = DestinationManager.ResolveSubmittedDestination(
            DestinationComboBox.Text,
            DestinationComboBox.SelectedItem as DestinationOption);

        SynologyDownloadStationClient client = GetOrCreateClient();
        var picker = new NasFolderPickerWindow(client, currentDest)
        {
            Owner = this
        };

        if (picker.ShowDialog() == true && !string.IsNullOrEmpty(picker.SelectedFolderPath))
        {
            RefreshDestinationOptions(picker.SelectedFolderPath);
        }
    }

    private async void StartDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        if (!_settings.HasConnectionConfig)
        {
            SetSettingsExpanded(true);
            ShowStatus("Nejprve vyplňte a uložte připojení k Synology NAS.", StatusKind.Error);
            ServerUrlTextBox.Focus();
            return;
        }

        string urlText = UrlTextBox.Text.Trim();
        bool hasUrl = !string.IsNullOrEmpty(urlText);
        bool hasFile = !string.IsNullOrEmpty(_selectedTorrentPath);

        if (!hasUrl && !hasFile)
        {
            ShowStatus("Vložte odkaz (URL/magnet) nebo vyberte soubor .torrent.", StatusKind.Error);
            UrlTextBox.Focus();
            return;
        }

        if (hasUrl && !UrlHelper.IsValidDownloadUrl(urlText))
        {
            ShowStatus("Zadaný odkaz není platný. Použijte magnet:, http://, https:// nebo ftp://.", StatusKind.Error);
            UrlTextBox.Focus();
            return;
        }

        string resolvedDest = DestinationManager.ResolveSubmittedDestination(
            DestinationComboBox.Text,
            DestinationComboBox.SelectedItem as DestinationOption);
        string? destination = string.IsNullOrEmpty(resolvedDest) ? null : resolvedDest;

        SetBusy(true);
        ShowStatus("Odesílám na Synology...", StatusKind.Info);

        var addedItems = new List<string>();

        try
        {
            SynologyDownloadStationClient client = GetOrCreateClient();

            if (hasUrl)
            {
                await client.CreateTaskFromUrlAsync(urlText, destination);
                addedItems.Add(SummarizeUrl(urlText));
                UrlTextBox.Clear();
            }

            if (hasFile && _selectedTorrentPath is not null)
            {
                string filePath = _selectedTorrentPath;
                string fileName = Path.GetFileName(filePath);
                await client.CreateTaskFromFileAsync(filePath, destination);
                addedItems.Add(fileName);
                ClearSelectedTorrentFile();
            }

            _settings.RecentCustomDestinations = DestinationManager.RecordCustomDestination(
                _settings.RecentCustomDestinations,
                _settings.FavoriteDestinations,
                resolvedDest);
            _settings.LastSelectedDestination = resolvedDest;

            try
            {
                _settingsStore.Save(_settings);
            }
            catch
            {
                // Best-effort persistence of destination history should not hide a successful download start.
            }

            RefreshDestinationOptions(resolvedDest);
            DownloadSubmitted?.Invoke(this, EventArgs.Empty);

            string timestamp = DateTime.Now.ToString("HH:mm:ss");
            string destLabel = string.IsNullOrEmpty(resolvedDest) ? "výchozí složka" : resolvedDest;
            ShowStatus($"[{timestamp}] Stahování spuštěno ({destLabel}): {string.Join(", ", addedItems)}", StatusKind.Success);
        }
        catch (Exception ex)
        {
            string prefix = addedItems.Count > 0
                ? $"Částečně přidáno ({string.Join(", ", addedItems)}), ale další položka selhala: "
                : string.Empty;
            ShowStatus(prefix + ex.Message, StatusKind.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static string SummarizeUrl(string url)
    {
        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            return "magnet odkaz";
        }

        return url.Length > 60 ? url[..57] + "..." : url;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideToTray();
        }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            HideToTray();
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        ResetClient();
    }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    private enum StatusKind
    {
        Info,
        Success,
        Error
    }
}
