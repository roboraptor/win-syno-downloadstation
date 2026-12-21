using SynoDownloadStation.Models;
using SynoDownloadStation.Services;
using Xunit;

namespace SynoDownloadStation.Tests;

public class DestinationManagerTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ///   ", "")]
    [InlineData("/video/filmy/", "video/filmy")]
    [InlineData(@"  \downloads\\serialy\  ", "downloads/serialy")]
    [InlineData("downloads//tmp///iso", "downloads/tmp/iso")]
    public void NormalizePath_NormalizesSlashesAndWhitespace(string? input, string expected)
    {
        Assert.Equal(expected, DestinationManager.NormalizePath(input));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("video/filmy", "/video/filmy")]
    [InlineData("/video/filmy/", "/video/filmy")]
    public void ToFileStationPath_PrependsLeadingSlashWhenNonEmpty(string? input, string expected)
    {
        Assert.Equal(expected, DestinationManager.ToFileStationPath(input));
    }

    [Fact]
    public void NormalizeFavorites_PreservesOrderAndDeduplicatesCaseInsensitively()
    {
        var raw = new[] { "/video/filmy", "  ", "DOWNLOADS", "Video/Filmy/", "music\\flac" };

        List<string> result = DestinationManager.NormalizeFavorites(raw);

        Assert.Equal(new[] { "video/filmy", "DOWNLOADS", "music/flac" }, result);
    }

    [Fact]
    public void RecordCustomDestination_EnforcesMaxTwoAndExcludesFavorites()
    {
        var favorites = new[] { "video/filmy", "downloads" };
        List<string> recents = new();

        recents = DestinationManager.RecordCustomDestination(recents, favorites, "");
        Assert.Empty(recents);

        recents = DestinationManager.RecordCustomDestination(recents, favorites, "/Video/Filmy/");
        Assert.Empty(recents);

        recents = DestinationManager.RecordCustomDestination(recents, favorites, "tmp/a");
        recents = DestinationManager.RecordCustomDestination(recents, favorites, "tmp/b");
        recents = DestinationManager.RecordCustomDestination(recents, favorites, "tmp/c");
        Assert.Equal(new[] { "tmp/c", "tmp/b" }, recents);

        // Re-using an existing custom path moves it to index 0.
        recents = DestinationManager.RecordCustomDestination(recents, favorites, "TMP/B");
        Assert.Equal(new[] { "TMP/B", "tmp/c" }, recents);

        // Promoting a recent custom path to favorites removes it from recents.
        List<string> pruned = DestinationManager.PruneRecents(recents, new[] { "video/filmy", "tmp/b" });
        Assert.Equal(new[] { "tmp/c" }, pruned);
    }

    [Fact]
    public void BuildQuickOptions_OrdersFavoritesThenMaxTwoRecentsThenDefaultWithoutDuplicates()
    {
        var settings = new AppSettings
        {
            FavoriteDestinations = new List<string> { "video/filmy", "downloads" },
            RecentCustomDestinations = new List<string> { "downloads", "tmp/one", "tmp/two", "tmp/three" },
            DefaultDestination = "archive/default"
        };

        List<DestinationOption> options = DestinationManager.BuildQuickOptions(settings);

        Assert.Equal(6, options.Count);
        Assert.Equal(("video/filmy", DestinationOptionKind.Favorite), (options[0].Path, options[0].Kind));
        Assert.Equal(("downloads", DestinationOptionKind.Favorite), (options[1].Path, options[1].Kind));
        Assert.Equal(("tmp/one", DestinationOptionKind.RecentCustom), (options[2].Path, options[2].Kind));
        Assert.Equal(("tmp/two", DestinationOptionKind.RecentCustom), (options[3].Path, options[3].Kind));
        Assert.Equal(("archive/default", DestinationOptionKind.NasDefault), (options[4].Path, options[4].Kind));
        Assert.Equal((string.Empty, DestinationOptionKind.NasDefault), (options[5].Path, options[5].Kind));
        Assert.Equal(DestinationManager.NasDefaultDisplayText, options[5].InputText);
    }

    [Fact]
    public void ResolveInitialDestination_FollowsPriorityOrder()
    {
        Assert.Equal("last/path", DestinationManager.ResolveInitialDestination(new AppSettings
        {
            LastSelectedDestination = "/last/path/",
            DefaultDestination = "default/path",
            FavoriteDestinations = new List<string> { "fav/path" }
        }));

        Assert.Equal("default/path", DestinationManager.ResolveInitialDestination(new AppSettings
        {
            DefaultDestination = "default/path",
            FavoriteDestinations = new List<string> { "fav/path" }
        }));

        Assert.Equal("fav/path", DestinationManager.ResolveInitialDestination(new AppSettings
        {
            FavoriteDestinations = new List<string> { "fav/path" }
        }));

        Assert.Equal(string.Empty, DestinationManager.ResolveInitialDestination(new AppSettings()));
    }

    [Fact]
    public void ResolveSubmittedDestination_HandlesSelectedDefaultAndCustomText()
    {
        var defaultOption = new DestinationOption(string.Empty, DestinationManager.NasDefaultDisplayText, DestinationOptionKind.NasDefault);
        Assert.Equal(string.Empty, DestinationManager.ResolveSubmittedDestination(DestinationManager.NasDefaultDisplayText, defaultOption));
        Assert.Equal(string.Empty, DestinationManager.ResolveSubmittedDestination("   ", null));
        Assert.Equal("video/serialy", DestinationManager.ResolveSubmittedDestination(@" \video\serialy\ ", defaultOption));
    }
}
