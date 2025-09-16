// File: Options.cs
// .NET 9 Console app that uploads one or more local directories to a WebDAV endpoint (recursive)
// Usage examples:
//   webdavsaver --url https://dav.example.com/remote.php/dav/files/user --user alice --pass secret --remote backups C:\Data D:\Photos
//   webdavsaver --url https://dav.example.com/dav --token "<PAT_OR_APP_PASSWORD>" --remote my-archive ./docs
// You can also pass settings via environment variables: WEBDAV_URL, WEBDAV_USER, WEBDAV_PASS, WEBDAV_TOKEN
namespace ZeeKer.Cloud.Saver.Core.Models;

public sealed class Options
{
    public string? BaseUrl { get; init; }
    public string? User { get; init; }
    public string? Pass { get; init; }
    public string? Token { get; init; }
    public string? RemoteRoot { get; init; }
    public List<string>? LocalDirs { get; init; }
    public bool Overwrite { get; init; }
    public bool FailFast { get; init; }

    public static Options Parse(string[] args)
    {
        // Defaults from env
        string? url = Environment.GetEnvironmentVariable("WEBDAV_URL");
        string? user = Environment.GetEnvironmentVariable("WEBDAV_USER");
        string? pass = Environment.GetEnvironmentVariable("WEBDAV_PASS");
        string? token = Environment.GetEnvironmentVariable("WEBDAV_TOKEN");
        string? remote = null;
        bool overwrite = false;
        bool failfast = false;
        var dirs = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-h":
                case "--help":
                    PrintHelp();
                    Environment.Exit(0);
                    break;
                case "--url":
                    url = Next(args, ref i, "--url требует значение");
                    break;
                case "--user":
                    user = Next(args, ref i, "--user требует значение");
                    break;
                case "--pass":
                    pass = Next(args, ref i, "--pass требует значение");
                    break;
                case "--token":
                    token = Next(args, ref i, "--token требует значение");
                    break;
                case "--remote":
                    remote = Next(args, ref i, "--remote требует значение");
                    break;
                case "--overwrite":
                    overwrite = true; break;
                case "--failfast":
                    failfast = true; break;
                default:
                    if (args[i].StartsWith("-"))
                        throw new ArgumentException($"Неизвестный аргумент: {args[i]}");
                    dirs.Add(args[i]);
                    break;
            }
        }

        return new Options
        {
            BaseUrl = url,
            User = user,
            Pass = pass,
            Token = token,
            RemoteRoot = remote ?? string.Empty,
            LocalDirs = dirs,
            Overwrite = overwrite,
            FailFast = failfast
        };
    }

    public bool IsValid(out string why)
    {
        if (string.IsNullOrWhiteSpace(BaseUrl))
        {
            why = "Не указан WebDAV URL (флаг --url или переменная окружения WEBDAV_URL).";
            return false;
        }
        if ((string.IsNullOrWhiteSpace(User) || string.IsNullOrEmpty(Pass)) && string.IsNullOrWhiteSpace(Token))
        {
            why = "Нужны учетные данные: либо --user+--pass, либо --token.";
            return false;
        }
        if (LocalDirs is null || LocalDirs.Count == 0)
        {
            why = "Укажите минимум одну локальную директорию для загрузки.";
            return false;
        }
        why = string.Empty;
        return true;
    }

    private static string Next(string[] args, ref int i, string err)
    {
        if (i + 1 >= args.Length) throw new ArgumentException(err);
        return args[++i];
    }

    public static void PrintHelp()
    {
        Console.WriteLine(@"WebDav Saver — простая загрузка директорий по протоколу WebDAV (recursive)


Использование:
webdavsaver --url <WEBDAV_BASE_URL> (--user <USER> --pass <PASS> | --token <TOKEN>) --remote <REMOTE_DIR> <LOCAL_DIR> [<LOCAL_DIR> ...]


Параметры:
--url Базовый WebDAV URL (например, https://dav.example.com/remote.php/dav/files/alice)
--user Имя пользователя (Basic-авторизация)
--pass Пароль (Basic-авторизация)
--token Токен (Bearer)
--remote Корневая директория на сервере (опц.) — без начального/конечного '/'
--overwrite Перезаписывать существующие файлы
--failfast Останавливать выполнение при первой ошибке
-h, --help Показать эту справку


Переменные окружения (альтернатива флагам): WEBDAV_URL, WEBDAV_USER, WEBDAV_PASS, WEBDAV_TOKEN
Примеры:
webdavsaver --url https://dav.example.com/dav --user alice --pass secret --remote backups C:\\Data D:\\Photos
webdavsaver --url https://dav.example.com/dav --token 123456 --remote nightly ./build_artifacts
");
    }
}