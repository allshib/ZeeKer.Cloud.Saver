using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Web;


namespace ZeeKer.Cloud.Saver;

public sealed class WebDavUploader
{
    private readonly HttpClient _http;
    private readonly Uri _baseUri;

    public WebDavUploader(HttpClient http, string baseUrl, string remoteRoot)
    {
        _http = http;
        _baseUri = new Uri(AppendSlash(baseUrl));
        RemoteRoot = remoteRoot.Trim('/');
    }

    public string RemoteRoot { get; }

    public async Task UploadFileAsync(string localFilePath, string remoteRelativePath, bool overwrite, CancellationToken token)
    {
        // Ensure directory structure exists via MKCOL on each level
        var remoteDir = Path.GetDirectoryName(remoteRelativePath)?.Replace('\\', '/').Trim('/') ?? string.Empty;
        if (!string.IsNullOrEmpty(remoteDir))
        {
            await EnsureRemoteDirectoryTreeAsync(remoteDir, token);
        }

        // PUT the file
        var remoteUrl = BuildRemoteUrl(remoteRelativePath);

        if (!overwrite)
        {
            // Try to detect existing file with HEAD
            using var head = new HttpRequestMessage(HttpMethod.Head, remoteUrl);
            using var headResp = await _http.SendAsync(head);
            if (headResp.IsSuccessStatusCode)
            {
                Console.WriteLine($"[=] Пропуск: уже существует {remoteRelativePath}");
                return;
            }
        }

        await PutFileAsync(localFilePath, remoteUrl);
        Console.WriteLine($"[✓] Загружено: {remoteRelativePath}");
    }

    private async Task EnsureRemoteDirectoryTreeAsync(string remoteDir, CancellationToken token)
    {
        var parts = remoteDir.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var path = new StringBuilder();
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0) path.Append('/');
            path.Append(parts[i]);
            var url = BuildRemoteUrl(path.ToString()) + "/"; // dirs end with '/'
            await MkcolIfMissingAsync(url, token);
        }
    }

    private async Task MkcolIfMissingAsync(string collectionUrl, CancellationToken token)
    {
        // Check existence with PROPFIND depth 0
        var propfindBody = """
<?xml version="1.0" encoding="utf-8" ?>
<D:propfind xmlns:D="DAV:">
  <D:prop>
    <D:resourcetype/>
  </D:prop>
</D:propfind>
""";
        using var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), collectionUrl)
        {
            Content = new StringContent(propfindBody, Encoding.UTF8, "application/xml")
        };
        req.Headers.Add("Depth", "0");
        using var resp = await _http.SendAsync(req, token);
        if (resp.IsSuccessStatusCode)
        {
            return; // exists
        }

        // Try MKCOL
        using var mk = new HttpRequestMessage(new HttpMethod("MKCOL"), collectionUrl);
        using var mkResp = await _http.SendAsync(mk, token);
        if (mkResp.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.Conflict)
        {
            // Might already exist or parent missing; caller builds parents sequentially, so OK to continue
            return;
        }
        mkResp.EnsureSuccessStatusCode();
    }

    private async Task PutFileAsync(string localFilePath, string remoteUrl)
    {
        using var fs = File.OpenRead(localFilePath);
        using var req = new HttpRequestMessage(HttpMethod.Put, remoteUrl)
        {
            Content = new StreamContent(fs)
        };
        // Optional: set content type based on extension
        var mime = MimeFor(localFilePath);
        if (mime is not null)
            req.Content.Headers.ContentType = new MediaTypeHeaderValue(mime);

        // Some servers support If-None-Match to avoid overwrite; caller handles via HEAD, so no header here

        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
    }

    private string BuildRemoteUrl(string relativePath)
    {
        var escaped = string.Join('/', relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(HttpUtility.UrlPathEncode));
        var root = string.IsNullOrEmpty(RemoteRoot) ? string.Empty : RemoteRoot + "/";
        return new Uri(_baseUri, root + escaped).ToString();
    }

    private static string AppendSlash(string url) => url.EndsWith('/') ? url : url + "/";

    private static string? MimeFor(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".txt" => "text/plain",
            ".html" or ".htm" => "text/html",
            ".json" => "application/json",
            ".xml" => "application/xml",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".pdf" => "application/pdf",
            ".zip" => "application/zip",
            ".gz" => "application/gzip",
            ".csv" => "text/csv",
            _ => null
        };
    }
}
