using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SynoDownloadStation.Services;

namespace SynoDownloadStation;

public partial class NasFolderPickerWindow : Window
{
    private static readonly SolidColorBrush InfoBackground = CreateFrozenBrush("#EFF6FF");
    private static readonly SolidColorBrush InfoBorder = CreateFrozenBrush("#BFDBFE");
    private static readonly SolidColorBrush InfoForeground = CreateFrozenBrush("#1E40AF");

    private static readonly SolidColorBrush ErrorBackground = CreateFrozenBrush("#FEF2F2");
    private static readonly SolidColorBrush ErrorBorder = CreateFrozenBrush("#FECACA");
    private static readonly SolidColorBrush ErrorForeground = CreateFrozenBrush("#991B1B");

    private readonly SynologyDownloadStationClient _client;
    private string _currentPath;
    private bool _isLoading;

    public string? SelectedFolderPath { get; private set; }

    public NasFolderPickerWindow(SynologyDownloadStationClient client, string? initialPath = null)
    {
        InitializeComponent();
        Icon = AppIconFactory.CreateWindowIconSource(64);
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _currentPath = DestinationManager.NormalizePath(initialPath);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await LoadFolderAsync(_currentPath);
    }

    private async Task LoadFolderAsync(string path)
    {
        if (_isLoading)
        {
            return;
        }

        string normalized = DestinationManager.NormalizePath(path);
        SetLoading(true);
        ShowStatus("Načítám složky ze Synology...", isError: false);

        try
        {
            IReadOnlyList<SynologyFolderItem> folders = await _client.ListFoldersAsync(normalized);
            _currentPath = normalized;
            FoldersListBox.ItemsSource = folders;
            FoldersListBox.SelectedItem = null;
            CurrentPathText.Text = string.IsNullOrEmpty(_currentPath)
                ? "Kořen (sdílené složky)"
                : _currentPath;
            CurrentPathText.ToolTip = CurrentPathText.Text;
            UpButton.IsEnabled = !string.IsNullOrEmpty(_currentPath);

            if (folders.Count == 0)
            {
                ShowStatus("Tato složka neobsahuje žádné podsložky.", isError: false);
            }
            else
            {
                HideStatus();
            }

            UpdateSelectionPreview();
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, isError: true);
        }
        finally
        {
            SetLoading(false);
        }
    }

    private void SetLoading(bool loading)
    {
        _isLoading = loading;
        UpButton.IsEnabled = !loading && !string.IsNullOrEmpty(_currentPath);
        RefreshButton.IsEnabled = !loading;
        FoldersListBox.IsEnabled = !loading;
        Cursor = loading ? Cursors.Wait : Cursors.Arrow;
        UpdateSelectionPreview();
    }

    private string GetEffectiveSelection()
    {
        if (FoldersListBox.SelectedItem is SynologyFolderItem selected)
        {
            return selected.Path;
        }

        return _currentPath;
    }

    private void UpdateSelectionPreview()
    {
        string effective = GetEffectiveSelection();
        if (string.IsNullOrEmpty(effective))
        {
            SelectedPreviewText.Text = "(žádná)";
            SelectedPreviewText.ToolTip = null;
            SelectButton.IsEnabled = false;
        }
        else
        {
            SelectedPreviewText.Text = effective;
            SelectedPreviewText.ToolTip = effective;
            SelectButton.IsEnabled = !_isLoading;
        }
    }

    private void ShowStatus(string message, bool isError)
    {
        StatusText.Text = message;
        if (isError)
        {
            StatusBanner.Background = ErrorBackground;
            StatusBanner.BorderBrush = ErrorBorder;
            StatusText.Foreground = ErrorForeground;
        }
        else
        {
            StatusBanner.Background = InfoBackground;
            StatusBanner.BorderBrush = InfoBorder;
            StatusText.Foreground = InfoForeground;
        }

        StatusBanner.Visibility = Visibility.Visible;
    }

    private void HideStatus()
    {
        StatusBanner.Visibility = Visibility.Collapsed;
    }

    private async void UpButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_currentPath))
        {
            return;
        }

        int lastSlash = _currentPath.LastIndexOf('/');
        string parent = lastSlash > 0 ? _currentPath[..lastSlash] : string.Empty;
        await LoadFolderAsync(parent);
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadFolderAsync(_currentPath);
    }

    private void FoldersListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSelectionPreview();
    }

    private async void FoldersListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FoldersListBox.SelectedItem is SynologyFolderItem folder)
        {
            await LoadFolderAsync(folder.Path);
        }
    }

    private async void FoldersListBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && FoldersListBox.SelectedItem is SynologyFolderItem folder)
        {
            e.Handled = true;
            await LoadFolderAsync(folder.Path);
        }
    }

    private void SelectButton_Click(object sender, RoutedEventArgs e)
    {
        string effective = GetEffectiveSelection();
        if (string.IsNullOrEmpty(effective))
        {
            return;
        }

        SelectedFolderPath = effective;
        DialogResult = true;
        Close();
    }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
