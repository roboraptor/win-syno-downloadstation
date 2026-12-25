namespace SynoDownloadStation.Models;

public sealed class AppSettings
{
    public string ServerUrl { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string EncryptedPassword { get; set; } = string.Empty;
    public string DefaultDestination { get; set; } = string.Empty;
    public bool IgnoreSslErrors { get; set; }
    public bool ShowActiveDownloadsInWindow { get; set; }
    public List<string> FavoriteDestinations { get; set; } = new();
    public List<string> RecentCustomDestinations { get; set; } = new();
    public string LastSelectedDestination { get; set; } = string.Empty;

    public bool HasConnectionConfig =>
        !string.IsNullOrWhiteSpace(ServerUrl) &&
        !string.IsNullOrWhiteSpace(Username);
}
