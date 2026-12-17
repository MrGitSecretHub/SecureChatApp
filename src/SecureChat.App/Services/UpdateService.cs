using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Maui.ApplicationModel;

namespace SecureChat.App.Services;

/// <summary>
/// Проверка GitHub Releases и установка APK на Android.
/// Запрос к API неавторизованный (лимит 60 запросов/час), поэтому проверка
/// автоматически запускается не чаще одного раза в сутки.
/// </summary>
public sealed class UpdateService
{
    private const string LatestReleaseUrl =
        "https://api.github.com/repos/MrGitSecretHub/SecureChatApp/releases/latest";
    private const string LastCheckKey = "update.last.check";
    private const long CheckIntervalSeconds = 24 * 60 * 60;

    private static readonly HttpClient Http = CreateClient();
    private readonly SemaphoreSlim _cacheLock = new(1, 1);
    private bool _prompting;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"SecureChatApp/{AppVersion.Display}");
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    /// <summary>Автоматическая проверка при запуске (не чаще раза в сутки).</summary>
    public Task CheckOnStartupAsync(Page page)
    {
        // Остатки прошлых обновлений (архив, распакованные файлы) не должны
        // задерживаться в кэше — чистим после запуска, когда install-скрипт уже отработал.
        _ = CleanupStaleUpdateCacheAsync();
        return CheckAsync(page, force: false);
    }

    private async Task CleanupStaleUpdateCacheAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            await _cacheLock.WaitAsync();
            try
            {
                if (_prompting)
                {
                    return;
                }

#if WINDOWS
                DeleteWindowsUpdateCacheDirectoryQuietly();
                DeleteEmptyWindowsUpdatesParent();
#elif ANDROID
                var parent = Path.Combine(FileSystem.CacheDirectory, "updates");
                if (Directory.Exists(parent))
                {
                    Directory.Delete(parent, recursive: true);
                }
#endif
            }
            finally
            {
                _cacheLock.Release();
            }
        }
        catch
        {
            // Очистка кэша не должна мешать запуску приложения.
        }
    }

#if WINDOWS
    private static string WindowsUpdateCacheDirectory =>
        Path.Combine(FileSystem.CacheDirectory, "updates", "win");

    private static void DeleteWindowsUpdateCacheDirectoryQuietly()
    {
        try
        {
            var dir = WindowsUpdateCacheDirectory;
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // Файл может быть занят старым apply-update.ps1 — удалится при следующем запуске.
        }
    }

    private static void DeleteEmptyWindowsUpdatesParent()
    {
        try
        {
            var parent = Path.Combine(FileSystem.CacheDirectory, "updates");
            if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
            {
                Directory.Delete(parent);
            }
        }
        catch
        {
            // Не критично.
        }
    }
#endif

    /// <summary>Проверка по кнопке в настройках — всегда.</summary>
    public Task CheckManuallyAsync(Page page) => CheckAsync(page, force: true);

    private async Task CheckAsync(Page page, bool force)
    {
        if (_prompting) return;
        if (!force)
        {
            var last = Preferences.Get(LastCheckKey, 0L);
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - last < CheckIntervalSeconds) return;
        }
        Preferences.Set(LastCheckKey, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        _prompting = true;
        try
        {
            var release = await Http.GetFromJsonAsync<GitHubRelease>(LatestReleaseUrl);
            if (release is null || string.IsNullOrWhiteSpace(release.TagName)) return;

            if (!TryParseVersion(release.TagName, out var latest)) return;
            var current = AppVersion.Parsed;
            if (latest <= new Version(current.Major, current.Minor, current.Build))
            {
                if (force)
                {
                    await page.DisplayAlert(
                        Loc.T("update_title", "Обновление"),
                        Loc.T("update_current", "У вас последняя версия."),
                        Loc.T("common_ok", "OK"));
                }
                return;
            }

#if WINDOWS
            var asset = release.Assets?.FirstOrDefault(item =>
                item.Name?.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase) == true &&
                !string.IsNullOrWhiteSpace(item.BrowserDownloadUrl));
#else
            var asset = release.Assets?.FirstOrDefault(item =>
                item.Name?.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) == true &&
                !string.IsNullOrWhiteSpace(item.BrowserDownloadUrl));
#endif
            if (asset?.BrowserDownloadUrl is null) return;

            var answer = await page.DisplayAlert(
                Loc.T("update_title", "Обновление"),
                string.Format(Loc.T("update_available", "Доступна версия {0}. Скачать и установить?"), release.TagName),
                Loc.T("update_download", "Скачать"),
                Loc.T("update_later", "Позже"));
            if (!answer) return;

            await DownloadAndInstallAsync(page, asset.BrowserDownloadUrl, asset.Name!);
        }
        catch
        {
            if (force)
            {
                await page.DisplayAlert(
                    Loc.T("update_title", "Обновление"),
                    Loc.T("update_failed", "Не удалось проверить обновление."),
                    Loc.T("common_ok", "OK"));
            }
        }
        finally
        {
            _prompting = false;
        }
    }

    private static bool TryParseVersion(string tag, out Version version)
    {
        var raw = tag.Trim().TrimStart('v', 'V');
        var dash = raw.IndexOf('-');
        if (dash >= 0) raw = raw[..dash];
        if (!raw.Contains('.')) raw += ".0";
        return Version.TryParse(raw, out version!);
    }

    private async Task DownloadAndInstallAsync(Page page, string url, string fileName)
    {
#if ANDROID
        try
        {
            var dir = Path.Combine(FileSystem.CacheDirectory, "updates");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, fileName);

            using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                using var stream = await response.Content.ReadAsStreamAsync();
                using var file = File.Create(path);
                await stream.CopyToAsync(file);
            }

            InstallApk(path);
        }
        catch
        {
            await page.DisplayAlert(
                Loc.T("update_title", "Обновление"),
                Loc.T("update_failed", "Не удалось скачать обновление."),
                Loc.T("common_ok", "OK"));
        }
#elif WINDOWS
        var dir = WindowsUpdateCacheDirectory;
        var scriptStarted = false;
        await _cacheLock.WaitAsync();
        try
        {
            DeleteWindowsUpdateCacheDirectoryQuietly();
            Directory.CreateDirectory(dir);

            var zipPath = Path.Combine(dir, fileName);
            using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                using var stream = await response.Content.ReadAsStreamAsync();
                using var file = File.Create(zipPath);
                await stream.CopyToAsync(file);
            }

            var staging = Path.Combine(dir, "app");
            ZipFile.ExtractToDirectory(zipPath, staging, overwriteFiles: true);

            var appDir = AppContext.BaseDirectory
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var scriptPath = Path.Combine(dir, "apply-update.ps1");
            // После копирования файлов скрипт удаляет распакованные файлы,
            // архив, себя и пустые папки кэша обновления.
            var script = $@"param([int]$TargetPid)
$ErrorActionPreference = 'Stop'
$app = '{appDir.Replace("'", "''")}'
$src = '{staging.Replace("'", "''")}'
$dir = Split-Path -Parent $src
try {{
    while (Get-Process -Id $TargetPid -ErrorAction SilentlyContinue) {{ Start-Sleep -Milliseconds 200 }}
    Start-Sleep -Milliseconds 800
    Copy-Item -Path (Join-Path $src '*') -Destination $app -Recurse -Force
    Start-Process -FilePath (Join-Path $app 'SecureChat.App.exe')
}}
finally {{
    Remove-Item -LiteralPath $src -Recurse -Force -ErrorAction SilentlyContinue
    Get-ChildItem -LiteralPath $dir -Filter '*.zip' -File -ErrorAction SilentlyContinue |
        Remove-Item -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $dir) {{
        if (-not (Get-ChildItem -LiteralPath $dir -Force -ErrorAction SilentlyContinue)) {{
            Remove-Item -LiteralPath $dir -Force -ErrorAction SilentlyContinue
        }}
    }}
    $parent = Split-Path -Parent $dir
    if ($parent -and (Test-Path -LiteralPath $parent)) {{
        if (-not (Get-ChildItem -LiteralPath $parent -Force -ErrorAction SilentlyContinue)) {{
            Remove-Item -LiteralPath $parent -Force -ErrorAction SilentlyContinue
        }}
    }}
}}
";
            await File.WriteAllTextAsync(scriptPath, script);

            var startInfo = new ProcessStartInfo(
                "powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" -TargetPid {Environment.ProcessId}")
            {
                UseShellExecute = true,
                CreateNoWindow = true
            };
            Process.Start(startInfo);
            scriptStarted = true;

            await page.DisplayAlert(
                Loc.T("update_title", "Обновление"),
                Loc.T("update_restart_hint", "Обновление скачано. Приложение закроется и запустится снова."),
                Loc.T("common_ok", "OK"));
            Environment.Exit(0);
        }
        catch
        {
            if (!scriptStarted)
            {
                // Неудачная загрузка не должна оставлять мусор в кэше.
                DeleteWindowsUpdateCacheDirectoryQuietly();
                DeleteEmptyWindowsUpdatesParent();
            }

            await page.DisplayAlert(
                Loc.T("update_title", "Обновление"),
                Loc.T("update_failed", "Не удалось скачать обновление."),
                Loc.T("common_ok", "OK"));
        }
        finally
        {
            _cacheLock.Release();
        }
#else
        await page.DisplayAlert(
            Loc.T("update_title", "Обновление"),
            Loc.T("update_desktop_hint", "Обновление доступно только для Windows и Android."),
            Loc.T("common_ok", "OK"));
#endif
    }

#if ANDROID
    private static void InstallApk(string path)
    {
        var context = Android.App.Application.Context;
        var file = new Java.IO.File(path);
        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(
            context, $"{context.PackageName}.fileprovider", file);

        var intent = new Android.Content.Intent(Android.Content.Intent.ActionView);
        intent.SetDataAndType(uri, "application/vnd.android.package-archive");
        intent.AddFlags(Android.Content.ActivityFlags.GrantReadUriPermission);
        intent.AddFlags(Android.Content.ActivityFlags.NewTask);
        context.StartActivity(intent);
    }
#endif

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubAsset>? Assets { get; set; }
    }

    private sealed class GitHubAsset
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("browser_download_url")]
        public string? BrowserDownloadUrl { get; set; }
    }
}
