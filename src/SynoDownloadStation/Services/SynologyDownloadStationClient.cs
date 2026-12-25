using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using SynoDownloadStation.Models;

namespace SynoDownloadStation.Services;

public sealed record SynologyFolderItem(string Name, string Path);

public sealed class SynologyDownloadStationClient : IDisposable
{
    private const string AuthApiName = "SYNO.API.Auth";
    private const string Ds1TaskApiName = "SYNO.DownloadStation.Task";
    private const string Ds2TaskApiName = "SYNO.DownloadStation2.Task";
    private const string FileStationListApiName = "SYNO.FileStation.List";
    private const string SessionName = "DownloadStation";

    private readonly Uri _baseUri;
    private readonly string _baseUrl;
    private readonly string _username;
    private readonly string _password;
    private readonly HttpClient _httpClient;
    private readonly CookieContainer? _cookieContainer;
    private readonly bool _ownsHttpClient;

    private ApiEndpointInfo? _authInfo;
    private ApiEndpointInfo? _ds2TaskInfo;
    private ApiEndpointInfo? _ds1TaskInfo;
    private ApiEndpointInfo? _fileStationListInfo;
    private string? _sid;
    private string? _synoToken;
    private bool _disposed;

    private sealed record ApiEndpointInfo(string Path, int MinVersion, int MaxVersion);

    public SynologyDownloadStationClient(string serverUrl, string username, string password, bool ignoreSslErrors)
    {
        _baseUrl = UrlHelper.NormalizeServerUrl(serverUrl);
        _baseUri = new Uri(_baseUrl, UriKind.Absolute);
        _username = username?.Trim() ?? string.Empty;
        _password = password ?? string.Empty;
        _cookieContainer = new CookieContainer();

        var handler = new HttpClientHandler
        {
            CookieContainer = _cookieContainer,
            UseCookies = true
        };

        if (ignoreSslErrors)
        {
            handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
        }

        _httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        _ownsHttpClient = true;
    }

    public SynologyDownloadStationClient(
        string serverUrl,
        string username,
        string password,
        HttpClient httpClient,
        CookieContainer? cookieContainer = null,
        bool ownsHttpClient = false)
    {
        _baseUrl = UrlHelper.NormalizeServerUrl(serverUrl);
        _baseUri = new Uri(_baseUrl, UriKind.Absolute);
        _username = username?.Trim() ?? string.Empty;
        _password = password ?? string.Empty;
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _cookieContainer = cookieContainer;
        _ownsHttpClient = ownsHttpClient;
    }

    public async Task<string> TestConnectionAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();

        _authInfo = null;
        _ds2TaskInfo = null;
        _ds1TaskInfo = null;
        _fileStationListInfo = null;
        _sid = null;
        _synoToken = null;

        await QueryApiInfoAsync(ct).ConfigureAwait(false);
        await LoginAsync(ct).ConfigureAwait(false);

        return _ds2TaskInfo is not null
            ? "Připojeno (DownloadStation2 API)"
            : "Připojeno (DownloadStation API)";
    }

    public async Task CreateTaskFromUrlAsync(string downloadUrl, string? destination = null, CancellationToken ct = default)
    {
        ThrowIfDisposed();

        if (!UrlHelper.IsValidDownloadUrl(downloadUrl))
        {
            throw new ArgumentException("Zadejte platný odkaz (magnet:, http://, https:// nebo ftp://).", nameof(downloadUrl));
        }

        string trimmedUrl = downloadUrl.Trim();
        string cleanDest = NormalizeDestination(destination);

        await ExecuteWithSessionRetryAsync(async token =>
        {
            if (_ds2TaskInfo is not null)
            {
                try
                {
                    await CreateTaskFromUrlV2Async(_ds2TaskInfo, trimmedUrl, cleanDest, token).ConfigureAwait(false);
                    return;
                }
                catch (SynologyApiException ex) when (IsFallbackEligible(ex) && _ds1TaskInfo is not null)
                {
                    // Fallback to legacy DownloadStation API.
                }
            }

            if (_ds1TaskInfo is null)
            {
                throw new SynologyApiException(
                    "Na Synology nebyla nalezena podporovaná verze API Download Station.",
                    apiContext: "Task");
            }

            await CreateTaskFromUrlV1Async(_ds1TaskInfo, trimmedUrl, cleanDest, token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    public async Task CreateTaskFromFileAsync(string filePath, string? destination = null, CancellationToken ct = default)
    {
        ThrowIfDisposed();

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("Vybraný .torrent soubor nebyl nalezen.", filePath);
        }

        byte[] fileBytes = await File.ReadAllBytesAsync(filePath, ct).ConfigureAwait(false);
        string fileName = Path.GetFileName(filePath);
        string cleanDest = NormalizeDestination(destination);

        await ExecuteWithSessionRetryAsync(async token =>
        {
            if (_ds2TaskInfo is not null)
            {
                try
                {
                    await CreateTaskFromFileV2Async(_ds2TaskInfo, fileName, fileBytes, cleanDest, token).ConfigureAwait(false);
                    return;
                }
                catch (SynologyApiException ex) when (IsFallbackEligible(ex) && _ds1TaskInfo is not null)
                {
                    // Fallback to legacy DownloadStation API.
                }
            }

            if (_ds1TaskInfo is null)
            {
                throw new SynologyApiException(
                    "Na Synology nebyla nalezena podporovaná verze API Download Station.",
                    apiContext: "Task");
            }

            await CreateTaskFromFileV1Async(_ds1TaskInfo, fileName, fileBytes, cleanDest, token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    private static readonly HashSet<string> ActiveStringStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "downloading",
        "waiting",
        "finishing",
        "hash_checking",
        "filehosting_waiting",
        "extracting"
    };

    private static readonly HashSet<int> ActiveIntStatuses = new()
    {
        1, // waiting
        2, // downloading
        4, // finishing
        6, // hash_checking
        9, // filehosting_waiting
        10 // extracting
    };

    public async Task<int> GetActiveDownloadCountAsync(CancellationToken ct = default)
    {
        IReadOnlyList<ActiveDownloadTask> tasks = await GetActiveDownloadsAsync(ct).ConfigureAwait(false);
        return tasks.Count;
    }

    public async Task<IReadOnlyList<ActiveDownloadTask>> GetActiveDownloadsAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();

        IReadOnlyList<ActiveDownloadTask> tasks = Array.Empty<ActiveDownloadTask>();

        await ExecuteWithSessionRetryAsync(async token =>
        {
            if (_ds1TaskInfo is not null)
            {
                try
                {
                    tasks = await ListActiveDownloadsV1Async(_ds1TaskInfo, token).ConfigureAwait(false);
                    return;
                }
                catch (SynologyApiException ex) when (IsFallbackEligible(ex) && _ds2TaskInfo is not null)
                {
                    // Fallback to DownloadStation2 API.
                }
            }

            if (_ds2TaskInfo is null)
            {
                throw new SynologyApiException(
                    "Na Synology nebyla nalezena podporovaná verze API Download Station.",
                    apiContext: "Task");
            }

            tasks = await ListActiveDownloadsV2Async(_ds2TaskInfo, token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);

        return tasks;
    }

    private async Task<IReadOnlyList<ActiveDownloadTask>> ListActiveDownloadsV1Async(ApiEndpointInfo info, CancellationToken ct)
    {
        var fields = new[]
        {
            new KeyValuePair<string, string>("api", Ds1TaskApiName),
            new KeyValuePair<string, string>("version", "1"),
            new KeyValuePair<string, string>("method", "list"),
            new KeyValuePair<string, string>("additional", "detail,transfer"),
            new KeyValuePair<string, string>("limit", "-1")
        };

        string url = BuildAuthenticatedUrl(info.Path);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(fields)
        };
        AttachAuthHeaders(request);

        using JsonDocument doc = await SendAndParseAsync(request, "Task", ct).ConfigureAwait(false);
        return ParseActiveDownloads(doc);
    }

    private async Task<IReadOnlyList<ActiveDownloadTask>> ListActiveDownloadsV2Async(ApiEndpointInfo info, CancellationToken ct)
    {
        int version = Math.Clamp(Math.Min(info.MaxVersion, 2), info.MinVersion, 2);
        var fields = new[]
        {
            new KeyValuePair<string, string>("api", Ds2TaskApiName),
            new KeyValuePair<string, string>("version", version.ToString(CultureInfo.InvariantCulture)),
            new KeyValuePair<string, string>("method", "list"),
            new KeyValuePair<string, string>("additional", "[\"detail\",\"transfer\"]"),
            new KeyValuePair<string, string>("limit", "-1")
        };

        string url = BuildAuthenticatedUrl(info.Path);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(fields)
        };
        AttachAuthHeaders(request);

        using JsonDocument doc = await SendAndParseAsync(request, "Task", ct).ConfigureAwait(false);
        return ParseActiveDownloads(doc);
    }

    internal static IReadOnlyList<ActiveDownloadTask> ParseActiveDownloads(JsonDocument doc)
    {
        if (!doc.RootElement.TryGetProperty("data", out JsonElement data))
        {
            return Array.Empty<ActiveDownloadTask>();
        }

        JsonElement tasksElement;
        if (data.TryGetProperty("tasks", out JsonElement t1) && t1.ValueKind == JsonValueKind.Array)
        {
            tasksElement = t1;
        }
        else if (data.TryGetProperty("task", out JsonElement t2) && t2.ValueKind == JsonValueKind.Array)
        {
            tasksElement = t2;
        }
        else
        {
            return Array.Empty<ActiveDownloadTask>();
        }

        var activeTasks = new List<ActiveDownloadTask>();
        foreach (JsonElement task in tasksElement.EnumerateArray())
        {
            if (!task.TryGetProperty("status", out JsonElement statusEl))
            {
                continue;
            }

            bool isActive = statusEl.ValueKind switch
            {
                JsonValueKind.String => statusEl.GetString() is string s && ActiveStringStatuses.Contains(s),
                JsonValueKind.Number => statusEl.TryGetInt32(out int code) && ActiveIntStatuses.Contains(code),
                _ => false
            };

            if (!isActive)
            {
                continue;
            }

            string title = task.TryGetProperty("title", out JsonElement titleEl) && titleEl.ValueKind == JsonValueKind.String
                ? (titleEl.GetString() ?? string.Empty).Trim()
                : string.Empty;
            if (string.IsNullOrEmpty(title))
            {
                title = "(bez názvu)";
            }

            long totalSize = TryReadInt64(task, "size") ?? 0;
            long downloaded = 0;
            long speed = 0;
            int? seeders = null;

            if (task.TryGetProperty("additional", out JsonElement additional) && additional.ValueKind == JsonValueKind.Object)
            {
                if (additional.TryGetProperty("transfer", out JsonElement transfer) && transfer.ValueKind == JsonValueKind.Object)
                {
                    downloaded = TryReadInt64(transfer, "size_downloaded") ?? 0;
                    speed = TryReadInt64(transfer, "speed_download") ?? 0;
                }

                if (additional.TryGetProperty("detail", out JsonElement detail) && detail.ValueKind == JsonValueKind.Object)
                {
                    if (downloaded == 0)
                    {
                        downloaded = TryReadInt64(detail, "completed_size") ?? 0;
                    }

                    if (speed == 0)
                    {
                        speed = TryReadInt64(detail, "speed_download") ?? 0;
                    }

                    seeders = TryReadInt32(detail, "connected_seeders");
                }
            }

            activeTasks.Add(new ActiveDownloadTask(title, totalSize, downloaded, speed, seeders));
        }

        return activeTasks
            .OrderByDescending(t => t.SpeedDownloadBytesPerSec)
            .ThenByDescending(t => t.ProgressPercent)
            .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static long? TryReadInt64(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out JsonElement el))
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long num))
        {
            return num;
        }

        if (el.ValueKind == JsonValueKind.String &&
            long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
        {
            return parsed;
        }

        return null;
    }

    private static int? TryReadInt32(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out JsonElement el))
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int num))
        {
            return num;
        }

        if (el.ValueKind == JsonValueKind.String &&
            int.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return parsed;
        }

        return null;
    }

    public async Task<IReadOnlyList<SynologyFolderItem>> ListFoldersAsync(string? folderPath = null, CancellationToken ct = default)
    {
        ThrowIfDisposed();

        IReadOnlyList<SynologyFolderItem> result = Array.Empty<SynologyFolderItem>();

        await ExecuteWithSessionRetryAsync(async token =>
        {
            if (_fileStationListInfo is null)
            {
                throw new SynologyApiException(
                    "Na Synology není dostupné API File Station (SYNO.FileStation.List). Cestu složky můžete zadat ručně.",
                    apiContext: "FileStation");
            }

            int version = Math.Clamp(Math.Min(_fileStationListInfo.MaxVersion, 2), _fileStationListInfo.MinVersion, 2);
            string normalizedParent = DestinationManager.NormalizePath(folderPath);
            bool isRoot = string.IsNullOrEmpty(normalizedParent);

            var parameters = new List<KeyValuePair<string, string>>
            {
                new("api", FileStationListApiName),
                new("version", version.ToString(CultureInfo.InvariantCulture)),
                new("method", isRoot ? "list_share" : "list"),
                new("sort_by", "name"),
                new("sort_direction", "asc")
            };

            if (!isRoot)
            {
                parameters.Add(new("folder_path", DestinationManager.ToFileStationPath(normalizedParent)));
                parameters.Add(new("filetype", "dir"));
            }

            string url = BuildAuthenticatedUrl(_fileStationListInfo.Path);
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new FormUrlEncodedContent(parameters)
            };
            AttachAuthHeaders(request);

            using JsonDocument doc = await SendAndParseAsync(request, "FileStation", token).ConfigureAwait(false);
            result = ParseFolderList(doc, isRoot ? "shares" : "files");
        }, ct).ConfigureAwait(false);

        return result;
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        if (_disposed || string.IsNullOrEmpty(_sid) || _authInfo is null)
        {
            return;
        }

        string sid = _sid;
        _sid = null;
        _synoToken = null;

        try
        {
            string url = $"{_baseUrl}/webapi/{_authInfo.Path}";
            using var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("api", AuthApiName),
                new KeyValuePair<string, string>("version", "1"),
                new KeyValuePair<string, string>("method", "logout"),
                new KeyValuePair<string, string>("session", SessionName),
                new KeyValuePair<string, string>("_sid", sid)
            });

            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
            using HttpResponseMessage _ = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort logout.
        }
    }

    private async Task QueryApiInfoAsync(CancellationToken ct)
    {
        string url = $"{_baseUrl}/webapi/query.cgi?api=SYNO.API.Info&version=1&method=query&query={AuthApiName},{Ds1TaskApiName},{Ds2TaskApiName},{FileStationListApiName}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using JsonDocument doc = await SendAndParseAsync(request, "Common", ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("data", out JsonElement data))
        {
            throw new SynologyApiException("Synology vrátilo neúplnou odpověď při zjišťování API.", apiContext: "Common");
        }

        _authInfo = ParseEndpointInfo(data, AuthApiName)
            ?? new ApiEndpointInfo("auth.cgi", 1, 3);
        _ds2TaskInfo = ParseEndpointInfo(data, Ds2TaskApiName);
        _ds1TaskInfo = ParseEndpointInfo(data, Ds1TaskApiName);
        _fileStationListInfo = ParseEndpointInfo(data, FileStationListApiName);

        if (_ds2TaskInfo is null && _ds1TaskInfo is null)
        {
            throw new SynologyApiException(
                "Na Synology není dostupná aplikace Download Station. Ověřte, že je nainstalovaná a spuštěná.",
                apiContext: "Task");
        }
    }

    private async Task LoginAsync(CancellationToken ct)
    {
        if (_authInfo is null)
        {
            await QueryApiInfoAsync(ct).ConfigureAwait(false);
        }

        ApiEndpointInfo auth = _authInfo!;
        int authVersion = auth.MaxVersion >= 6
            ? 6
            : Math.Clamp(auth.MaxVersion, auth.MinVersion, 3);

        var parameters = new List<KeyValuePair<string, string>>
        {
            new("api", AuthApiName),
            new("version", authVersion.ToString(CultureInfo.InvariantCulture)),
            new("method", "login"),
            new("account", _username),
            new("passwd", _password),
            new("session", SessionName),
            new("format", "sid")
        };

        if (authVersion >= 6)
        {
            parameters.Add(new("enable_syno_token", "yes"));
        }

        string url = $"{_baseUrl}/webapi/{auth.Path}";
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(parameters)
        };

        using JsonDocument doc = await SendAndParseAsync(request, "Auth", ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("data", out JsonElement data) ||
            !data.TryGetProperty("sid", out JsonElement sidElement) ||
            string.IsNullOrWhiteSpace(sidElement.GetString()))
        {
            throw new SynologyApiException("Přihlášení k Synology selhalo: chybí ID relace (sid).", apiContext: "Auth");
        }

        _sid = sidElement.GetString();
        _synoToken = data.TryGetProperty("synotoken", out JsonElement tokenElement)
            ? tokenElement.GetString()
            : null;

        if (_cookieContainer is not null && !string.IsNullOrEmpty(_sid))
        {
            _cookieContainer.Add(_baseUri, new Cookie("id", _sid, "/", _baseUri.Host));
        }
    }

    private async Task ExecuteWithSessionRetryAsync(Func<CancellationToken, Task> action, CancellationToken ct)
    {
        if (_authInfo is null || (_ds2TaskInfo is null && _ds1TaskInfo is null))
        {
            await QueryApiInfoAsync(ct).ConfigureAwait(false);
        }

        if (string.IsNullOrEmpty(_sid))
        {
            await LoginAsync(ct).ConfigureAwait(false);
        }

        try
        {
            await action(ct).ConfigureAwait(false);
        }
        catch (SynologyApiException ex) when (ex.ErrorCode is 106 or 107 or 119)
        {
            _sid = null;
            _synoToken = null;
            await LoginAsync(ct).ConfigureAwait(false);
            await action(ct).ConfigureAwait(false);
        }
    }

    private async Task CreateTaskFromUrlV2Async(ApiEndpointInfo info, string downloadUrl, string cleanDest, CancellationToken ct)
    {
        int version = Math.Clamp(Math.Min(info.MaxVersion, 2), info.MinVersion, 2);
        var fields = new[]
        {
            new KeyValuePair<string, string>("api", Ds2TaskApiName),
            new KeyValuePair<string, string>("version", version.ToString(CultureInfo.InvariantCulture)),
            new KeyValuePair<string, string>("method", "create"),
            new KeyValuePair<string, string>("type", "\"url\""),
            new KeyValuePair<string, string>("url", JsonSerializer.Serialize(new[] { downloadUrl })),
            new KeyValuePair<string, string>("destination", JsonSerializer.Serialize(cleanDest)),
            new KeyValuePair<string, string>("create_list", "false")
        };

        string url = BuildAuthenticatedUrl(info.Path);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(fields)
        };
        AttachAuthHeaders(request);

        using JsonDocument _ = await SendAndParseAsync(request, "Task", ct).ConfigureAwait(false);
    }

    private async Task CreateTaskFromUrlV1Async(ApiEndpointInfo info, string downloadUrl, string cleanDest, CancellationToken ct)
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("api", Ds1TaskApiName),
            new("version", "1"),
            new("method", "create"),
            new("uri", downloadUrl)
        };

        if (!string.IsNullOrEmpty(cleanDest))
        {
            fields.Add(new("destination", cleanDest));
        }

        string url = BuildAuthenticatedUrl(info.Path);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(fields)
        };
        AttachAuthHeaders(request);

        using JsonDocument _ = await SendAndParseAsync(request, "Task", ct).ConfigureAwait(false);
    }

    private async Task CreateTaskFromFileV2Async(
        ApiEndpointInfo info,
        string fileName,
        byte[] fileBytes,
        string cleanDest,
        CancellationToken ct)
    {
        int version = Math.Clamp(Math.Min(info.MaxVersion, 2), info.MinVersion, 2);
        var fields = new List<KeyValuePair<string, string>>
        {
            new("api", Ds2TaskApiName),
            new("version", version.ToString(CultureInfo.InvariantCulture)),
            new("method", "create"),
            new("type", "\"file\""),
            new("file", "[\"torrent\"]"),
            new("create_list", "false")
        };

        if (!string.IsNullOrEmpty(cleanDest))
        {
            fields.Add(new("destination", JsonSerializer.Serialize(cleanDest)));
        }

        // Synology requires the uploaded binary file to be the absolute last multipart field.
        using ByteArrayContent multipart = BuildMultipartContent(fields, "torrent", fileName, fileBytes);

        string url = BuildAuthenticatedUrl(info.Path);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = multipart
        };
        AttachAuthHeaders(request);

        using JsonDocument _ = await SendAndParseAsync(request, "Task", ct).ConfigureAwait(false);
    }

    private async Task CreateTaskFromFileV1Async(
        ApiEndpointInfo info,
        string fileName,
        byte[] fileBytes,
        string cleanDest,
        CancellationToken ct)
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("api", Ds1TaskApiName),
            new("version", "1"),
            new("method", "create")
        };

        if (!string.IsNullOrEmpty(cleanDest))
        {
            fields.Add(new("destination", cleanDest));
        }

        // Synology requires the uploaded binary file to be the absolute last multipart field.
        using ByteArrayContent multipart = BuildMultipartContent(fields, "file", fileName, fileBytes);

        string url = BuildAuthenticatedUrl(info.Path);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = multipart
        };
        AttachAuthHeaders(request);

        using JsonDocument _ = await SendAndParseAsync(request, "Task", ct).ConfigureAwait(false);
    }

    private string BuildAuthenticatedUrl(string apiPath)
    {
        return $"{_baseUrl}/webapi/{apiPath}?_sid={Uri.EscapeDataString(_sid ?? string.Empty)}";
    }

    private void AttachAuthHeaders(HttpRequestMessage request)
    {
        if (!string.IsNullOrEmpty(_synoToken))
        {
            request.Headers.TryAddWithoutValidation("X-SYNO-TOKEN", _synoToken);
        }
    }

    private async Task<JsonDocument> SendAndParseAsync(HttpRequestMessage request, string errorContext, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (ex.InnerException is AuthenticationException)
        {
            throw new SynologyApiException(
                "Selhalo ověření SSL certifikátu Synology NAS. Pokud používáte self-signed certifikát, zaškrtněte v nastavení „Ignorovat chyby SSL certifikátu“.",
                apiContext: errorContext,
                innerException: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new SynologyApiException(
                $"Nelze se připojit k Synology NAS ({_baseUrl}): {ex.Message}",
                apiContext: errorContext,
                innerException: ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new SynologyApiException(
                "Vypršel časový limit připojení k Synology NAS. Zkontrolujte adresu a síť.",
                apiContext: errorContext,
                innerException: ex);
        }

        using (response)
        {
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                throw new SynologyApiException(
                    $"Synology vrátilo HTTP chybu {(int)response.StatusCode} ({response.ReasonPhrase}).",
                    apiContext: errorContext);
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(body);
            }
            catch (JsonException ex)
            {
                throw new SynologyApiException(
                    "Synology vrátilo neplatnou odpověď (očekáván JSON). Zkontrolujte adresu a port DSM.",
                    apiContext: errorContext,
                    innerException: ex);
            }

            if (doc.RootElement.TryGetProperty("success", out JsonElement successElement) && !successElement.GetBoolean())
            {
                int errorCode = 100;
                if (doc.RootElement.TryGetProperty("error", out JsonElement errorElement) &&
                    errorElement.TryGetProperty("code", out JsonElement codeElement) &&
                    codeElement.TryGetInt32(out int parsedCode))
                {
                    errorCode = parsedCode;
                }

                doc.Dispose();
                string message = SynologyErrorMapper.GetMessage(errorCode, errorContext);
                throw new SynologyApiException(message, errorCode, errorContext);
            }

            return doc;
        }
    }

    private static ByteArrayContent BuildMultipartContent(
        IReadOnlyList<KeyValuePair<string, string>> fields,
        string fileFieldName,
        string fileName,
        byte[] fileBytes)
    {
        // Format matches Sonarr's DownloadStationTaskProxyV2 / HttpRequestBuilder for strict DSM 7 parsing:
        // unquoted boundary, CRLF endings, no Content-Type on text fields, ASCII filename only (no filename*=).
        string boundary = "-----------------------------" + Guid.NewGuid().ToString("N")[..14];
        string safeFileName = UrlHelper.SanitizeAsciiFileName(fileName);

        using var bodyStream = new MemoryStream();
        using (var writer = new StreamWriter(bodyStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 1024, leaveOpen: true))
        {
            foreach (KeyValuePair<string, string> field in fields)
            {
                writer.Write($"--{boundary}\r\n");
                writer.Write($"Content-Disposition: form-data; name=\"{field.Key}\"\r\n");
                writer.Write("\r\n");
                writer.Write($"{field.Value}\r\n");
            }

            writer.Write($"--{boundary}\r\n");
            writer.Write($"Content-Disposition: form-data; name=\"{fileFieldName}\"; filename=\"{safeFileName}\"\r\n");
            writer.Write("Content-Type: application/octet-stream\r\n");
            writer.Write("\r\n");
            writer.Flush();

            bodyStream.Write(fileBytes, 0, fileBytes.Length);

            writer.Write($"\r\n--{boundary}--\r\n");
            writer.Flush();
        }

        var content = new ByteArrayContent(bodyStream.ToArray());
        content.Headers.TryAddWithoutValidation("Content-Type", $"multipart/form-data; boundary={boundary}");
        return content;
    }

    private static ApiEndpointInfo? ParseEndpointInfo(JsonElement data, string apiName)
    {
        if (!data.TryGetProperty(apiName, out JsonElement element))
        {
            return null;
        }

        string? path = element.TryGetProperty("path", out JsonElement pathEl) ? pathEl.GetString() : null;
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        int minVersion = element.TryGetProperty("minVersion", out JsonElement minEl) && minEl.TryGetInt32(out int min) ? min : 1;
        int maxVersion = element.TryGetProperty("maxVersion", out JsonElement maxEl) && maxEl.TryGetInt32(out int max) ? max : 1;

        return new ApiEndpointInfo(path.TrimStart('/'), minVersion, maxVersion);
    }

    private static IReadOnlyList<SynologyFolderItem> ParseFolderList(JsonDocument doc, string arrayPropertyName)
    {
        var folders = new List<SynologyFolderItem>();
        if (!doc.RootElement.TryGetProperty("data", out JsonElement data) ||
            !data.TryGetProperty(arrayPropertyName, out JsonElement items) ||
            items.ValueKind != JsonValueKind.Array)
        {
            return folders;
        }

        foreach (JsonElement item in items.EnumerateArray())
        {
            if (item.TryGetProperty("isdir", out JsonElement isDirEl) && isDirEl.ValueKind == JsonValueKind.False)
            {
                continue;
            }

            string? name = item.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() : null;
            string? path = item.TryGetProperty("path", out JsonElement pathEl) ? pathEl.GetString() : null;
            string normalizedPath = DestinationManager.NormalizePath(path);

            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrEmpty(normalizedPath))
            {
                folders.Add(new SynologyFolderItem(name, normalizedPath));
            }
        }

        return folders;
    }

    private static string NormalizeDestination(string? destination)
    {
        return DestinationManager.NormalizePath(destination);
    }

    private static bool IsFallbackEligible(SynologyApiException ex)
    {
        return ex.ErrorCode is 102 or 103 or 104;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
