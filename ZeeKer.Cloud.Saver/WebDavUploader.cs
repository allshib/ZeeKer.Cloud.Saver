using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Web;
using System.Xml.Linq;
using ZeeKer.Cloud.Saver.Core.Models;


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
        var remoteDir = Path.GetDirectoryName(remoteRelativePath)?.Replace('\\', '/').Trim('/') ?? string.Empty;
        if (!string.IsNullOrEmpty(remoteDir))
            await EnsureRemoteDirectoryTreeAsync(remoteDir, token);

        var remoteUrl = BuildRemoteUrl(remoteRelativePath);

        // Получаем метаданные
        var meta = await GetRemoteMetaAsync(remoteUrl, token);
        var local = new FileInfo(localFilePath);

        // Решение: нужно ли обновлять
        var skip = ShouldSkip(
            local,
            meta,
            strictHash: false,                  // или передай из опций
            getLocalOcChecksum: null,           // если считаешь локальный oc:checksum — передай сюда
            strictCompareFunc: null             // или передай Func с GET+SHA256
        );

        if (skip)
        {
            Console.WriteLine($"[=] Пропуск: без изменений {remoteRelativePath}");
            return;
        }

        // Если не overwrite и файл существует — пропуск
        if (!overwrite && meta.Exists)
        {
            Console.WriteLine($"[=] Пропуск (существует и overwrite=false): {remoteRelativePath}");
            return;
        }

        // Загружаем: создаём новый или обновляем существующий
        await PutWithPreconditionsAsync(localFilePath, remoteUrl, meta.ETag, meta.LastModified, token);
        Console.WriteLine($"[✓] Актуализировано: {remoteRelativePath}");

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

    private async Task<WebDavMeta> GetRemoteMetaAsync(string remoteUrl, CancellationToken token)
    {
        // Попытка HEAD
        using (var head = new HttpRequestMessage(HttpMethod.Head, remoteUrl))
        using (var h = await _http.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, token))
        {
            if (h.StatusCode == HttpStatusCode.NotFound)
                return new WebDavMeta { Exists = false };

            if (h.IsSuccessStatusCode)
            {
                return new WebDavMeta
                {
                    Exists = true,
                    ETag = h.Headers.ETag?.Tag?.Trim(),
                    ContentLength = h.Content.Headers.ContentLength,
                    LastModified = h.Content.Headers.LastModified
                };
            }
            // если HEAD не поддерживается — идём дальше
        }

        // PROPFIND depth 0
        const string body = """
<?xml version="1.0" encoding="utf-8" ?>
<D:propfind xmlns:D="DAV:" xmlns:oc="http://owncloud.org/ns">
  <D:prop>
    <D:getcontentlength/>
    <D:getlastmodified/>
    <D:getetag/>
    <oc:checksum/>
  </D:prop>
</D:propfind>
""";
        using var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), remoteUrl)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/xml")
        };
        req.Headers.Add("Depth", "0");

        using var pf = await _http.SendAsync(req, token);
        if (pf.StatusCode == HttpStatusCode.NotFound)
            return new WebDavMeta { Exists = false };

        pf.EnsureSuccessStatusCode();

        var xml = await pf.Content.ReadAsStringAsync(token);
        var doc = XDocument.Parse(xml);

        static string? GetProp(XElement root, string localName)
            => root.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase))?.Value?.Trim();

        var rootEl = doc.Root ?? throw new InvalidOperationException("Empty WebDAV response.");

        long? len = null;
        if (long.TryParse(GetProp(rootEl, "getcontentlength"), out var l)) len = l;

        DateTimeOffset? lm = null;
        if (DateTimeOffset.TryParse(GetProp(rootEl, "getlastmodified"), out var lmd)) lm = lmd;

        var etag = GetProp(rootEl, "getetag");           // может быть в кавычках — это нормально
        if (!string.IsNullOrWhiteSpace(etag)) etag = etag.Trim();

        var ocChecksum = GetProp(rootEl, "checksum");    // oc:checksum тоже ловим по LocalName

        var meta = new WebDavMeta
        {
            Exists = true,
            ContentLength = len,
            LastModified = lm,
            ETag = string.IsNullOrWhiteSpace(etag) ? null : etag,
            OcChecksum = string.IsNullOrWhiteSpace(ocChecksum) ? null : ocChecksum
        };

        // Фолбэк: если ETag не пришёл — дешёвый GET 0-0 (многие сервера вернут ETag в заголовке)
        if (meta.ETag is null)
        {
            using var get = new HttpRequestMessage(HttpMethod.Get, remoteUrl);
            get.Headers.TryAddWithoutValidation("Range", "bytes=0-0");
            using var gr = await _http.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, token);
            if (gr.IsSuccessStatusCode || gr.StatusCode == HttpStatusCode.PartialContent)
                meta.ETag = gr.Headers.ETag?.Tag?.Trim();
        }

        return meta;
    }
    private async Task PutWithPreconditionsAsync(
    string localFilePath,
    string remoteUrl,
    string? rawEtag,                       // что вернули HEAD/PROPFIND/GET
    DateTimeOffset? lastModified,
    CancellationToken token)
    {
        var (etag, isWeak) = TryParseEtag(rawEtag);

        // Локальная функция, чтобы не дублировать тело запроса
        async Task<HttpResponseMessage> SendAsync(EntityTagHeaderValue? et, bool useIfUnmodifiedSince)
        {
            using var fs = File.OpenRead(localFilePath);
            var req = new HttpRequestMessage(HttpMethod.Put, remoteUrl)
            {
                Content = new StreamContent(fs)
            };
            var mime = MimeFor(localFilePath);
            if (mime is not null) req.Content.Headers.ContentType = new MediaTypeHeaderValue(mime);

            if (et is not null && !isWeak)
            {
                // Сильный ETag — корректно кладём в If-Match
                req.Headers.IfMatch.Add(et);
            }
            else if (useIfUnmodifiedSince && lastModified.HasValue)
            {
                // Фолбэк: нет/слабый ETag — используем If-Unmodified-Since
                req.Headers.IfUnmodifiedSince = lastModified;
            }
            else
            {
                // На случай гонок при создании
                req.Headers.TryAddWithoutValidation("If-None-Match", "*");
            }

            return await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);
        }

        // 1-я попытка
        using (var resp = await SendAsync(etag, useIfUnmodifiedSince: etag is null || isWeak))
        {
            if (resp.StatusCode == HttpStatusCode.PreconditionFailed)
            {
                // 2) Рефреш меты и повторить один раз
                var fresh = await GetRemoteMetaAsync(remoteUrl, token);
                var (etag2, isWeak2) = TryParseEtag(fresh.ETag);
                // повтор
                using var resp2 = await SendAsync(etag2, useIfUnmodifiedSince: etag2 is null || isWeak2);
                if (resp2.StatusCode == HttpStatusCode.PreconditionFailed)
                    throw new IOException("PreconditionFailed: ресурс изменился на сервере (ETag/Last-Modified не совпали).");
                resp2.EnsureSuccessStatusCode();
                return;
            }

            resp.EnsureSuccessStatusCode();
        }
    }

    private static bool ShouldSkip(FileInfo local, WebDavMeta meta, bool strictHash, Func<string?>? getLocalOcChecksum, Func<Task<bool>>? strictCompareFunc)
    {
        if (!meta.Exists) return false;

        // 1) Быстрый путь: длина и метка времени
        if (meta.ContentLength.HasValue && meta.ContentLength.Value == local.Length)
        {
            if (meta.LastModified.HasValue && meta.LastModified.Value >= local.LastWriteTimeUtc.AddSeconds(-1))
                return true; // совпадает по длине и не старее локального — считаем одинаковым

            // 2) Если есть checksum от сервера — сравним
            var localOc = getLocalOcChecksum?.Invoke();
            if (!string.IsNullOrEmpty(meta.OcChecksum) && !string.IsNullOrEmpty(localOc) && string.Equals(meta.OcChecksum, localOc, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // 3) Строгая проверка (опционально, может тянуть GET)
        if (strictHash && strictCompareFunc is not null)
            return strictCompareFunc().GetAwaiter().GetResult();

        return false;
    }

    private string BuildRemoteUrl(string relativePath)
    {
        var escaped = string.Join('/', relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(HttpUtility.UrlPathEncode));
        var root = string.IsNullOrEmpty(RemoteRoot) ? string.Empty : RemoteRoot + "/";
        return new Uri(_baseUri, root + escaped).ToString();
    }

    private static string AppendSlash(string url) => url.EndsWith('/') ? url : url + "/";
    private static (EntityTagHeaderValue? etag, bool isWeak) TryParseEtag(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (null, false);
        // raw может быть вида W/"abc" или "abc"
        if (!EntityTagHeaderValue.TryParse(raw.Trim(), out var et)) return (null, false);
        return (et, et.IsWeak);
    }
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
