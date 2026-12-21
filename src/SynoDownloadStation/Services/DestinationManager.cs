using SynoDownloadStation.Models;

namespace SynoDownloadStation.Services;

public enum DestinationOptionKind
{
    Favorite,
    RecentCustom,
    NasDefault
}

public sealed record DestinationOption(string Path, string InputText, DestinationOptionKind Kind)
{
    public string Badge => Kind switch
    {
        DestinationOptionKind.Favorite => "★",
        DestinationOptionKind.RecentCustom => "↺",
        _ => "•"
    };

    public string BadgeColor => Kind switch
    {
        DestinationOptionKind.Favorite => "#D97706",
        DestinationOptionKind.RecentCustom => "#2563EB",
        _ => "#6B7280"
    };

    public string KindLabel => Kind switch
    {
        DestinationOptionKind.Favorite => "Oblíbená",
        DestinationOptionKind.RecentCustom => "Historie",
        _ => "Výchozí"
    };

    public override string ToString() => InputText;
}

public static class DestinationManager
{
    public const int MaxRecentCustomCount = 2;
    public const string NasDefaultDisplayText = "(Výchozí složka v Download Station)";

    public static string NormalizePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string normalized = raw.Trim().Replace('\\', '/');
        while (normalized.Contains("//", StringComparison.Ordinal))
        {
            normalized = normalized.Replace("//", "/", StringComparison.Ordinal);
        }

        return normalized.Trim('/');
    }

    public static string ToFileStationPath(string? path)
    {
        string normalized = NormalizePath(path);
        return string.IsNullOrEmpty(normalized) ? string.Empty : "/" + normalized;
    }

    public static List<string> NormalizeFavorites(IEnumerable<string>? paths)
    {
        var result = new List<string>();
        if (paths is null)
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? raw in paths)
        {
            string normalized = NormalizePath(raw);
            if (!string.IsNullOrEmpty(normalized) && seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        return result;
    }

    public static List<string> PruneRecents(IEnumerable<string>? recents, IEnumerable<string>? favorites)
    {
        var result = new List<string>();
        if (recents is null)
        {
            return result;
        }

        var excluded = new HashSet<string>(NormalizeFavorites(favorites), StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string? raw in recents)
        {
            string normalized = NormalizePath(raw);
            if (string.IsNullOrEmpty(normalized) || excluded.Contains(normalized) || !seen.Add(normalized))
            {
                continue;
            }

            result.Add(normalized);
            if (result.Count >= MaxRecentCustomCount)
            {
                break;
            }
        }

        return result;
    }

    public static List<string> RecordCustomDestination(
        IEnumerable<string>? currentRecents,
        IEnumerable<string>? favorites,
        string? usedDestination)
    {
        string normalized = NormalizePath(usedDestination);
        var favList = NormalizeFavorites(favorites);
        var favSet = new HashSet<string>(favList, StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrEmpty(normalized) || favSet.Contains(normalized))
        {
            return PruneRecents(currentRecents, favList);
        }

        var combined = new List<string> { normalized };
        if (currentRecents is not null)
        {
            combined.AddRange(currentRecents);
        }

        return PruneRecents(combined, favList);
    }

    public static List<DestinationOption> BuildQuickOptions(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var options = new List<DestinationOption>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var favorites = NormalizeFavorites(settings.FavoriteDestinations);
        foreach (string fav in favorites)
        {
            if (seen.Add(fav))
            {
                options.Add(new DestinationOption(fav, fav, DestinationOptionKind.Favorite));
            }
        }

        var recents = PruneRecents(settings.RecentCustomDestinations, favorites);
        foreach (string recent in recents)
        {
            if (seen.Add(recent))
            {
                options.Add(new DestinationOption(recent, recent, DestinationOptionKind.RecentCustom));
            }
        }

        string defaultDest = NormalizePath(settings.DefaultDestination);
        if (!string.IsNullOrEmpty(defaultDest) && seen.Add(defaultDest))
        {
            options.Add(new DestinationOption(defaultDest, defaultDest, DestinationOptionKind.NasDefault));
        }

        options.Add(new DestinationOption(string.Empty, NasDefaultDisplayText, DestinationOptionKind.NasDefault));
        return options;
    }

    public static string ResolveInitialDestination(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string lastSelected = NormalizePath(settings.LastSelectedDestination);
        if (!string.IsNullOrEmpty(lastSelected))
        {
            return lastSelected;
        }

        string defaultDest = NormalizePath(settings.DefaultDestination);
        if (!string.IsNullOrEmpty(defaultDest))
        {
            return defaultDest;
        }

        var favorites = NormalizeFavorites(settings.FavoriteDestinations);
        return favorites.Count > 0 ? favorites[0] : string.Empty;
    }

    public static string ResolveSubmittedDestination(string? rawInputText, DestinationOption? selectedOption)
    {
        string trimmed = rawInputText?.Trim() ?? string.Empty;

        if (selectedOption is not null &&
            string.Equals(trimmed, selectedOption.InputText, StringComparison.Ordinal))
        {
            return selectedOption.Path;
        }

        if (string.IsNullOrEmpty(trimmed) ||
            string.Equals(trimmed, NasDefaultDisplayText, StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return NormalizePath(trimmed);
    }
}
