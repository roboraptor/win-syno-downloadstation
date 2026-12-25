using System.IO;
using SynoDownloadStation.Models;
using SynoDownloadStation.Services;
using Xunit;

namespace SynoDownloadStation.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly string _tempDir;

    public SettingsStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SynoDsTests_" + Guid.NewGuid().ToString("N"));
    }

    [Fact]
    public void Load_WhenFileMissing_ReturnsDefaults()
    {
        var store = new SettingsStore(Path.Combine(_tempDir, "missing.json"));

        AppSettings settings = store.Load();

        Assert.Equal(string.Empty, settings.ServerUrl);
        Assert.Equal(string.Empty, settings.Username);
        Assert.False(settings.HasConnectionConfig);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsAllProperties()
    {
        string filePath = Path.Combine(_tempDir, "nested", "settings.json");
        var store = new SettingsStore(filePath);
        var original = new AppSettings
        {
            ServerUrl = "https://192.168.1.50:5001",
            Username = "stahovani",
            EncryptedPassword = "abc==",
            DefaultDestination = "video/filmy",
            IgnoreSslErrors = true,
            ShowActiveDownloadsInWindow = true,
            FavoriteDestinations = new List<string> { "video/filmy", "downloads" },
            RecentCustomDestinations = new List<string> { "tmp/a", "tmp/b" },
            LastSelectedDestination = "tmp/a"
        };

        store.Save(original);
        AppSettings loaded = store.Load();

        Assert.Equal(original.ServerUrl, loaded.ServerUrl);
        Assert.Equal(original.Username, loaded.Username);
        Assert.Equal(original.EncryptedPassword, loaded.EncryptedPassword);
        Assert.Equal(original.DefaultDestination, loaded.DefaultDestination);
        Assert.True(loaded.IgnoreSslErrors);
        Assert.True(loaded.ShowActiveDownloadsInWindow);
        Assert.Equal(original.FavoriteDestinations, loaded.FavoriteDestinations);
        Assert.Equal(original.RecentCustomDestinations, loaded.RecentCustomDestinations);
        Assert.Equal(original.LastSelectedDestination, loaded.LastSelectedDestination);
        Assert.True(loaded.HasConnectionConfig);
    }

    [Fact]
    public void Load_WhenJsonCorrupted_ReturnsDefaults()
    {
        Directory.CreateDirectory(_tempDir);
        string filePath = Path.Combine(_tempDir, "settings.json");
        File.WriteAllText(filePath, "{ invalid json :::");
        var store = new SettingsStore(filePath);

        AppSettings settings = store.Load();

        Assert.False(settings.HasConnectionConfig);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
