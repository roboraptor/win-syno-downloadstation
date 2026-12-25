using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Web;
using SynoDownloadStation.Services;
using Xunit;

namespace SynoDownloadStation.Tests;

public class SynologyDownloadStationClientTests : IDisposable
{
    private readonly string _tempDir;

    public SynologyDownloadStationClientTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SynoDsClientTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    private sealed record CapturedRequest(
        HttpMethod Method,
        Uri Uri,
        string? ContentType,
        string? SynoTokenHeader,
        byte[] BodyBytes)
    {
        public string BodyText => Encoding.UTF8.GetString(BodyBytes);
    }

    private sealed class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<CapturedRequest, HttpResponseMessage> _responder;
        public List<CapturedRequest> Requests { get; } = new();

        public FakeHttpMessageHandler(Func<CapturedRequest, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            byte[] bodyBytes = request.Content is not null
                ? await request.Content.ReadAsByteArrayAsync(cancellationToken)
                : Array.Empty<byte>();

            string? synoToken = request.Headers.TryGetValues("X-SYNO-TOKEN", out var values)
                ? values.FirstOrDefault()
                : null;

            var captured = new CapturedRequest(
                request.Method,
                request.RequestUri!,
                request.Content?.Headers.ContentType?.ToString(),
                synoToken,
                bodyBytes);

            Requests.Add(captured);
            return _responder(captured);
        }
    }

    private static HttpResponseMessage JsonResponse(string json)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    [Fact]
    public async Task CreateTaskFromUrlAsync_Dsm7_UsesDs2ApiWithSynoTokenAndJsonParams()
    {
        const string magnet = "magnet:?xt=urn:btih:ABCDEF1234567890";
        var handler = new FakeHttpMessageHandler(req =>
        {
            if (req.Uri.AbsolutePath.EndsWith("query.cgi"))
            {
                return JsonResponse("""
                {
                  "success": true,
                  "data": {
                    "SYNO.API.Auth": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 7 },
                    "SYNO.DownloadStation2.Task": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 2 },
                    "SYNO.DownloadStation.Task": { "path": "DownloadStation/task.cgi", "minVersion": 1, "maxVersion": 3 }
                  }
                }
                """);
            }

            if (req.BodyText.Contains("method=login"))
            {
                return JsonResponse("""
                {
                  "success": true,
                  "data": { "sid": "SID_123", "synotoken": "TOKEN_XYZ" }
                }
                """);
            }

            return JsonResponse("""{ "success": true, "data": { "task_id": ["dbid_1"] } }""");
        });

        using var httpClient = new HttpClient(handler);
        using var client = new SynologyDownloadStationClient("https://192.168.1.50:5001", "user", "secret", httpClient);

        await client.CreateTaskFromUrlAsync(magnet);

        Assert.Equal(3, handler.Requests.Count);

        CapturedRequest loginReq = handler.Requests[1];
        var loginForm = HttpUtility.ParseQueryString(loginReq.BodyText);
        Assert.Equal("SYNO.API.Auth", loginForm["api"]);
        Assert.Equal("6", loginForm["version"]);
        Assert.Equal("yes", loginForm["enable_syno_token"]);

        CapturedRequest taskReq = handler.Requests[2];
        Assert.Contains("_sid=SID_123", taskReq.Uri.Query);
        Assert.Equal("TOKEN_XYZ", taskReq.SynoTokenHeader);
        var taskForm = HttpUtility.ParseQueryString(taskReq.BodyText);
        Assert.Equal("SYNO.DownloadStation2.Task", taskForm["api"]);
        Assert.Equal("2", taskForm["version"]);
        Assert.Equal("create", taskForm["method"]);
        Assert.Equal("\"url\"", taskForm["type"]);
        Assert.Equal($"[\"{magnet}\"]", taskForm["url"]);
        Assert.Equal("\"\"", taskForm["destination"]);
        Assert.Equal("false", taskForm["create_list"]);
    }

    [Fact]
    public async Task CreateTaskFromFileAsync_Dsm7_SendsUnquotedBoundaryCzechFileNameAndFilePartLast()
    {
        string torrentPath = Path.Combine(_tempDir, "test_český.torrent");
        byte[] payload = Encoding.ASCII.GetBytes("d8:announce15:http://test/ann4:infod4:name4:teste");
        await File.WriteAllBytesAsync(torrentPath, payload);

        var handler = new FakeHttpMessageHandler(req =>
        {
            if (req.Uri.AbsolutePath.EndsWith("query.cgi"))
            {
                return JsonResponse("""
                {
                  "success": true,
                  "data": {
                    "SYNO.API.Auth": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 7 },
                    "SYNO.DownloadStation2.Task": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 2 }
                  }
                }
                """);
            }

            if (req.BodyText.Contains("method=login"))
            {
                return JsonResponse("""{ "success": true, "data": { "sid": "SID_ABC", "synotoken": "TOK_1" } }""");
            }

            return JsonResponse("""{ "success": true, "data": {} }""");
        });

        using var httpClient = new HttpClient(handler);
        using var client = new SynologyDownloadStationClient("https://192.168.1.50:5001", "user", "secret", httpClient);

        await client.CreateTaskFromFileAsync(torrentPath, "downloads");

        CapturedRequest uploadReq = handler.Requests[2];
        Assert.NotNull(uploadReq.ContentType);
        Assert.StartsWith("multipart/form-data; boundary=-----------------------------", uploadReq.ContentType);
        Assert.DoesNotContain("\"", uploadReq.ContentType);

        string body = uploadReq.BodyText;
        Assert.Contains("name=\"type\"", body);
        Assert.Contains("\"file\"", body);
        Assert.Contains("[\"torrent\"]", body);
        Assert.Contains("name=\"create_list\"", body);
        Assert.Contains("name=\"destination\"", body);
        Assert.Contains("\"downloads\"", body);
        Assert.DoesNotContain("name=\"size\"", body);
        Assert.DoesNotContain("name=\"mtime\"", body);
        Assert.Contains("filename=\"test_cesky.torrent\"", body);
        Assert.DoesNotContain("filename*=", body);
        Assert.Contains("Content-Type: application/octet-stream", body);
        Assert.Contains("name=\"torrent\"", body);
        Assert.Contains("d8:announce15:http://test/ann4:infod4:name4:teste", body);

        // Verify the binary file field "torrent" is strictly the last part in the multipart body.
        int destIndex = body.IndexOf("name=\"destination\"", StringComparison.Ordinal);
        int torrentPartIndex = body.IndexOf("name=\"torrent\"", StringComparison.Ordinal);
        Assert.True(destIndex >= 0 && torrentPartIndex > destIndex);
    }

    [Fact]
    public async Task CreateTaskFromFileAsync_Dsm7_WhenDestinationEmpty_OmitsDestinationField()
    {
        string torrentPath = Path.Combine(_tempDir, "default_dest.torrent");
        await File.WriteAllBytesAsync(torrentPath, new byte[] { 10, 20, 30 });

        var handler = new FakeHttpMessageHandler(req =>
        {
            if (req.Uri.AbsolutePath.EndsWith("query.cgi"))
            {
                return JsonResponse("""
                {
                  "success": true,
                  "data": {
                    "SYNO.API.Auth": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 7 },
                    "SYNO.DownloadStation2.Task": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 2 }
                  }
                }
                """);
            }

            if (req.BodyText.Contains("method=login"))
            {
                return JsonResponse("""{ "success": true, "data": { "sid": "SID_DEF", "synotoken": "TOK_DEF" } }""");
            }

            return JsonResponse("""{ "success": true, "data": {} }""");
        });

        using var httpClient = new HttpClient(handler);
        using var client = new SynologyDownloadStationClient("https://192.168.1.50:5001", "user", "secret", httpClient);

        await client.CreateTaskFromFileAsync(torrentPath, null);

        string body = handler.Requests[2].BodyText;
        Assert.DoesNotContain("name=\"destination\"", body);
        Assert.DoesNotContain("filename*=", body);
        Assert.Contains("name=\"torrent\"; filename=\"default_dest.torrent\"", body);
    }

    [Fact]
    public async Task LegacyDs1Fallback_SupportsUrlAndFileUpload()
    {
        string torrentPath = Path.Combine(_tempDir, "legacy.torrent");
        await File.WriteAllBytesAsync(torrentPath, new byte[] { 1, 2, 3, 4 });

        var handler = new FakeHttpMessageHandler(req =>
        {
            if (req.Uri.AbsolutePath.EndsWith("query.cgi"))
            {
                return JsonResponse("""
                {
                  "success": true,
                  "data": {
                    "SYNO.API.Auth": { "path": "auth.cgi", "minVersion": 1, "maxVersion": 3 },
                    "SYNO.DownloadStation.Task": { "path": "DownloadStation/task.cgi", "minVersion": 1, "maxVersion": 1 }
                  }
                }
                """);
            }

            if (req.BodyText.Contains("method=login"))
            {
                return JsonResponse("""{ "success": true, "data": { "sid": "LEGACY_SID" } }""");
            }

            return JsonResponse("""{ "success": true }""");
        });

        using var httpClient = new HttpClient(handler);
        using var client = new SynologyDownloadStationClient("http://192.168.1.50:5000", "user", "pass", httpClient);

        await client.CreateTaskFromUrlAsync("https://example.com/file.iso", "downloads");
        await client.CreateTaskFromFileAsync(torrentPath, "downloads");

        CapturedRequest urlReq = handler.Requests[2];
        var urlForm = HttpUtility.ParseQueryString(urlReq.BodyText);
        Assert.Equal("SYNO.DownloadStation.Task", urlForm["api"]);
        Assert.Equal("https://example.com/file.iso", urlForm["uri"]);
        Assert.Equal("downloads", urlForm["destination"]);

        CapturedRequest fileReq = handler.Requests[3];
        string fileBody = fileReq.BodyText;
        int destIndex = fileBody.IndexOf("name=\"destination\"", StringComparison.Ordinal);
        int fileIndex = fileBody.IndexOf("name=\"file\"", StringComparison.Ordinal);
        Assert.True(destIndex >= 0 && fileIndex > destIndex);
    }

    [Fact]
    public async Task CreateTask_WhenSessionExpired106_RelogsAndRetriesOnce()
    {
        int loginCount = 0;
        int createCount = 0;

        var handler = new FakeHttpMessageHandler(req =>
        {
            if (req.Uri.AbsolutePath.EndsWith("query.cgi"))
            {
                return JsonResponse("""
                {
                  "success": true,
                  "data": {
                    "SYNO.API.Auth": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 6 },
                    "SYNO.DownloadStation2.Task": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 2 }
                  }
                }
                """);
            }

            if (req.BodyText.Contains("method=login"))
            {
                loginCount++;
                return JsonResponse($$"""{ "success": true, "data": { "sid": "SID_{{loginCount}}", "synotoken": "TOK_{{loginCount}}" } }""");
            }

            createCount++;
            if (createCount == 1)
            {
                return JsonResponse("""{ "success": false, "error": { "code": 106 } }""");
            }

            return JsonResponse("""{ "success": true, "data": {} }""");
        });

        using var httpClient = new HttpClient(handler);
        using var client = new SynologyDownloadStationClient("https://192.168.1.50:5001", "user", "pass", httpClient);

        await client.CreateTaskFromUrlAsync("https://example.com/ubuntu.iso");

        Assert.Equal(2, loginCount);
        Assert.Equal(2, createCount);
        Assert.Contains("_sid=SID_2", handler.Requests.Last().Uri.Query);
    }

    [Fact]
    public async Task TestConnection_WhenAuthFails400_ThrowsCzechSynologyApiException()
    {
        var handler = new FakeHttpMessageHandler(req =>
        {
            if (req.Uri.AbsolutePath.EndsWith("query.cgi"))
            {
                return JsonResponse("""
                {
                  "success": true,
                  "data": {
                    "SYNO.API.Auth": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 6 },
                    "SYNO.DownloadStation2.Task": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 2 }
                  }
                }
                """);
            }

            return JsonResponse("""{ "success": false, "error": { "code": 400 } }""");
        });

        using var httpClient = new HttpClient(handler);
        using var client = new SynologyDownloadStationClient("https://192.168.1.50:5001", "user", "wrong", httpClient);

        SynologyApiException ex = await Assert.ThrowsAsync<SynologyApiException>(() => client.TestConnectionAsync());

        Assert.Equal(400, ex.ErrorCode);
        Assert.Contains("Neplatné uživatelské jméno nebo heslo", ex.Message);
    }

    [Fact]
    public async Task ListFoldersAsync_Root_UsesListShareAndReturnsNormalizedPaths()
    {
        var handler = new FakeHttpMessageHandler(req =>
        {
            if (req.Uri.AbsolutePath.EndsWith("query.cgi"))
            {
                return JsonResponse("""
                {
                  "success": true,
                  "data": {
                    "SYNO.API.Auth": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 7 },
                    "SYNO.DownloadStation2.Task": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 2 },
                    "SYNO.FileStation.List": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 2 }
                  }
                }
                """);
            }

            if (req.BodyText.Contains("method=login"))
            {
                return JsonResponse("""{ "success": true, "data": { "sid": "SID_FS", "synotoken": "TOK_FS" } }""");
            }

            return JsonResponse("""
            {
              "success": true,
              "data": {
                "shares": [
                  { "name": "downloads", "path": "/downloads", "isdir": true },
                  { "name": "video", "path": "/video", "isdir": true }
                ]
              }
            }
            """);
        });

        using var httpClient = new HttpClient(handler);
        using var client = new SynologyDownloadStationClient("https://192.168.1.50:5001", "user", "pass", httpClient);

        IReadOnlyList<SynologyFolderItem> folders = await client.ListFoldersAsync();

        Assert.Equal(2, folders.Count);
        Assert.Equal(new SynologyFolderItem("downloads", "downloads"), folders[0]);
        Assert.Equal(new SynologyFolderItem("video", "video"), folders[1]);

        CapturedRequest listReq = handler.Requests[2];
        var form = HttpUtility.ParseQueryString(listReq.BodyText);
        Assert.Equal("SYNO.FileStation.List", form["api"]);
        Assert.Equal("2", form["version"]);
        Assert.Equal("list_share", form["method"]);
        Assert.Equal("TOK_FS", listReq.SynoTokenHeader);
    }

    [Fact]
    public async Task ListFoldersAsync_Subfolder_UsesListWithDirFilterAndLeadingSlash()
    {
        var handler = new FakeHttpMessageHandler(req =>
        {
            if (req.Uri.AbsolutePath.EndsWith("query.cgi"))
            {
                return JsonResponse("""
                {
                  "success": true,
                  "data": {
                    "SYNO.API.Auth": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 6 },
                    "SYNO.DownloadStation2.Task": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 2 },
                    "SYNO.FileStation.List": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 2 }
                  }
                }
                """);
            }

            if (req.BodyText.Contains("method=login"))
            {
                return JsonResponse("""{ "success": true, "data": { "sid": "SID_FS2", "synotoken": "TOK_FS2" } }""");
            }

            return JsonResponse("""
            {
              "success": true,
              "data": {
                "files": [
                  { "name": "Filmy", "path": "/video/Filmy", "isdir": true },
                  { "name": "readme.txt", "path": "/video/readme.txt", "isdir": false }
                ]
              }
            }
            """);
        });

        using var httpClient = new HttpClient(handler);
        using var client = new SynologyDownloadStationClient("https://192.168.1.50:5001", "user", "pass", httpClient);

        IReadOnlyList<SynologyFolderItem> folders = await client.ListFoldersAsync("video");

        Assert.Single(folders);
        Assert.Equal(new SynologyFolderItem("Filmy", "video/Filmy"), folders[0]);

        CapturedRequest listReq = handler.Requests[2];
        var form = HttpUtility.ParseQueryString(listReq.BodyText);
        Assert.Equal("list", form["method"]);
        Assert.Equal("/video", form["folder_path"]);
        Assert.Equal("dir", form["filetype"]);
    }

    [Fact]
    public async Task ListFoldersAsync_WhenFileStationUnavailable_ThrowsCzechSynologyApiException()
    {
        var handler = new FakeHttpMessageHandler(req =>
        {
            if (req.Uri.AbsolutePath.EndsWith("query.cgi"))
            {
                return JsonResponse("""
                {
                  "success": true,
                  "data": {
                    "SYNO.API.Auth": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 6 },
                    "SYNO.DownloadStation2.Task": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 2 }
                  }
                }
                """);
            }

            return JsonResponse("""{ "success": true, "data": { "sid": "SID_NOFS" } }""");
        });

        using var httpClient = new HttpClient(handler);
        using var client = new SynologyDownloadStationClient("https://192.168.1.50:5001", "user", "pass", httpClient);

        SynologyApiException ex = await Assert.ThrowsAsync<SynologyApiException>(() => client.ListFoldersAsync());

        Assert.Equal("FileStation", ex.ApiContext);
        Assert.Contains("File Station", ex.Message);
    }

    [Fact]
    public async Task GetActiveDownloadCountAsync_Ds1_CountsOnlyActiveStringStatuses()
    {
        var handler = new FakeHttpMessageHandler(req =>
        {
            if (req.Uri.AbsolutePath.EndsWith("query.cgi"))
            {
                return JsonResponse("""
                {
                  "success": true,
                  "data": {
                    "SYNO.API.Auth": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 7 },
                    "SYNO.DownloadStation.Task": { "path": "DownloadStation/task.cgi", "minVersion": 1, "maxVersion": 3 },
                    "SYNO.DownloadStation2.Task": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 2 }
                  }
                }
                """);
            }

            if (req.BodyText.Contains("method=login"))
            {
                return JsonResponse("""{ "success": true, "data": { "sid": "SID_POLL", "synotoken": "TOK_POLL" } }""");
            }

            return JsonResponse("""
            {
              "success": true,
              "data": {
                "tasks": [
                  { "id": "1", "status": "downloading" },
                  { "id": "2", "status": "waiting" },
                  { "id": "3", "status": "extracting" },
                  { "id": "4", "status": "finished" },
                  { "id": "5", "status": "seeding" },
                  { "id": "6", "status": "paused" },
                  { "id": "7", "status": "error" }
                ]
              }
            }
            """);
        });

        using var httpClient = new HttpClient(handler);
        using var client = new SynologyDownloadStationClient("https://192.168.1.50:5001", "user", "pass", httpClient);

        int activeCount = await client.GetActiveDownloadCountAsync();

        Assert.Equal(3, activeCount);
        CapturedRequest listReq = handler.Requests[2];
        var form = HttpUtility.ParseQueryString(listReq.BodyText);
        Assert.Equal("SYNO.DownloadStation.Task", form["api"]);
        Assert.Equal("list", form["method"]);
    }

    [Fact]
    public async Task GetActiveDownloadCountAsync_Ds2Fallback_CountsOnlyActiveIntStatuses()
    {
        var handler = new FakeHttpMessageHandler(req =>
        {
            if (req.Uri.AbsolutePath.EndsWith("query.cgi"))
            {
                return JsonResponse("""
                {
                  "success": true,
                  "data": {
                    "SYNO.API.Auth": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 7 },
                    "SYNO.DownloadStation.Task": { "path": "DownloadStation/task.cgi", "minVersion": 1, "maxVersion": 1 },
                    "SYNO.DownloadStation2.Task": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 2 }
                  }
                }
                """);
            }

            if (req.BodyText.Contains("method=login"))
            {
                return JsonResponse("""{ "success": true, "data": { "sid": "SID_POLL2", "synotoken": "TOK_POLL2" } }""");
            }

            if (req.BodyText.Contains("api=SYNO.DownloadStation.Task"))
            {
                return JsonResponse("""{ "success": false, "error": { "code": 102 } }""");
            }

            return JsonResponse("""
            {
              "success": true,
              "data": {
                "task": [
                  { "id": "1", "status": 1 },
                  { "id": "2", "status": 2 },
                  { "id": "3", "status": 5 },
                  { "id": "4", "status": 8 }
                ]
              }
            }
            """);
        });

        using var httpClient = new HttpClient(handler);
        using var client = new SynologyDownloadStationClient("https://192.168.1.50:5001", "user", "pass", httpClient);

        int activeCount = await client.GetActiveDownloadCountAsync();

        Assert.Equal(2, activeCount);
        CapturedRequest ds2Req = handler.Requests.Last();
        var form = HttpUtility.ParseQueryString(ds2Req.BodyText);
        Assert.Equal("SYNO.DownloadStation2.Task", form["api"]);
        Assert.Equal("[\"detail\",\"transfer\"]", form["additional"]);
    }

    [Fact]
    public async Task GetActiveDownloadsAsync_ParsesStringAndNumericMetricsSeedersAndEta()
    {
        var handler = new FakeHttpMessageHandler(req =>
        {
            if (req.Uri.AbsolutePath.EndsWith("query.cgi"))
            {
                return JsonResponse("""
                {
                  "success": true,
                  "data": {
                    "SYNO.API.Auth": { "path": "entry.cgi", "minVersion": 1, "maxVersion": 7 },
                    "SYNO.DownloadStation.Task": { "path": "DownloadStation/task.cgi", "minVersion": 1, "maxVersion": 3 }
                  }
                }
                """);
            }

            if (req.BodyText.Contains("method=login"))
            {
                return JsonResponse("""{ "success": true, "data": { "sid": "SID_DET", "synotoken": "TOK_DET" } }""");
            }

            return JsonResponse("""
            {
              "success": true,
              "data": {
                "tasks": [
                  {
                    "id": "1",
                    "title": "SlowHttp.zip",
                    "size": 1000,
                    "status": "downloading",
                    "additional": {
                      "transfer": { "size_downloaded": 250, "speed_download": 50 }
                    }
                  },
                  {
                    "id": "2",
                    "title": "Ubuntu-24.04-desktop.iso",
                    "size": "10000",
                    "status": "downloading",
                    "additional": {
                      "detail": { "connected_seeders": 14 },
                      "transfer": { "size_downloaded": "4000", "speed_download": "500" }
                    }
                  },
                  {
                    "id": "3",
                    "title": "Done.iso",
                    "size": "1000",
                    "status": "finished"
                  }
                ]
              }
            }
            """);
        });

        using var httpClient = new HttpClient(handler);
        using var client = new SynologyDownloadStationClient("https://192.168.1.50:5001", "user", "pass", httpClient);

        IReadOnlyList<SynoDownloadStation.Models.ActiveDownloadTask> tasks = await client.GetActiveDownloadsAsync();

        Assert.Equal(2, tasks.Count);
        CapturedRequest listReq = handler.Requests[2];
        var form = HttpUtility.ParseQueryString(listReq.BodyText);
        Assert.Equal("detail,transfer", form["additional"]);

        // Sorted by speed descending: Ubuntu (500 B/s) before SlowHttp (50 B/s).
        Assert.Equal("Ubuntu-24.04-desktop.iso", tasks[0].Title);
        Assert.Equal(40, tasks[0].ProgressPercent);
        Assert.Equal(14, tasks[0].Seeders);
        Assert.Equal(TimeSpan.FromSeconds(12), tasks[0].EstimatedTimeRemaining);

        Assert.Equal("SlowHttp.zip", tasks[1].Title);
        Assert.Equal(25, tasks[1].ProgressPercent);
        Assert.Null(tasks[1].Seeders);
        Assert.Equal(TimeSpan.FromSeconds(15), tasks[1].EstimatedTimeRemaining);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
