
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ZeeKer.Cloud.Saver.Core.Models;

namespace ZeeKer.Cloud.Saver;

public class WebdavSyncronizer : IDisposable
{
    private readonly HttpClient http;
    public WebdavSyncronizer()
    {
        http = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        });
    }

    public async Task Sync(Options opts, CancellationToken token)
    {
        // Auth: Basic (user+pass) or Bearer token
        if (!string.IsNullOrWhiteSpace(opts.User) && !string.IsNullOrEmpty(opts.Pass))
        {
            var bytes = Encoding.UTF8.GetBytes($"{opts.User}:{opts.Pass}");
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(bytes));
        }
        else if (!string.IsNullOrWhiteSpace(opts.Token))
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opts.Token);
        }

        http.Timeout = TimeSpan.FromMinutes(30);

        var uploader = new WebDavUploader(http, opts.BaseUrl!, opts.RemoteRoot!.Trim('/'));

        var totalFiles = 0;
        foreach (var dir in opts.LocalDirs!)
        {
            if (!Directory.Exists(dir))
            {
                Console.Error.WriteLine($"[!] Пропускаю: директория не найдена: {dir}");
                continue;
            }

            Console.WriteLine($"\n==> Загружаю директорию: {dir}");

            var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories);
            foreach (var file in files)
            {
                var rel = Path.GetRelativePath(dir, file).Replace('\\', '/');
                var remotePath = string.IsNullOrEmpty(opts.RemoteRoot) ? rel : $"{opts.RemoteRoot}/{rel}";
                try
                {
                    await uploader.UploadFileAsync(file, remotePath, overwrite: opts.Overwrite, token);
                    totalFiles++;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[x] Ошибка при загрузке '{file}': {ex.Message}");
                    if (opts.FailFast) throw;
                }
            }
        }

        Console.WriteLine($"\nГотово. Загружено файлов: {totalFiles}.");
    }

    public void Dispose()
    {
        http?.Dispose();
    }
}

