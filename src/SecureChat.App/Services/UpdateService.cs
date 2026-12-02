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
    public Task CheckOnStartupAsync(Page page) => CheckAsync(page, force: false);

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
        try
        {
            var dir = Path.Combine(FileSystem.CacheDirectory, "updates", "win");
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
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
            var script = $@"param([int]$TargetPid)
$app = '{appDir.Replace("'", "''")}'
$src = '{staging.Replace("'", "''")}'
while (Get-Process -Id $TargetPid -ErrorAction SilentlyContinue) {{ Start-Sleep -Milliseconds 200 }}
Start-Sleep -Milliseconds 800
Copy-Item -Path (Join-Path $src '*') -Destination $app -Recurse -Force
Start-Process -FilePath (Join-Path $app 'SecureChat.App.exe')
Remove-Item -Recurse -Force $src -ErrorAction SilentlyContinue
Remove-Item -Force $MyInvocation.MyCommand.Path -ErrorAction SilentlyContinue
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

            await page.DisplayAlert(
                Loc.T("update_title", "Обновление"),
                Loc.T("update_restart_hint", "Обновление скачано. Приложение закроется и запустится снова."),
                Loc.T("common_ok", "OK"));
            Environment.Exit(0);
        }
        catch
        {
            await page.DisplayAlert(
                Loc.T("update_title", "Обновление"),
                Loc.T("update_failed", "Не удалось скачать обновление."),
                Loc.T("common_ok", "OK"));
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
