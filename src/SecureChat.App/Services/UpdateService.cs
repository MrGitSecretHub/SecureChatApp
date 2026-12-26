using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Maui.ApplicationModel;
using SecureChat.App.Pages;

namespace SecureChat.App.Services;

public enum UpdateClientState
{
    Unknown,
    UpToDate,
    UpdateAvailable,
    Failed
}

/// <summary>
/// Проверка версий клиента и сервера.
/// Клиент сравнивается с последним GitHub Release (не чаще раза в сутки),
/// сервер сообщает свою версию и минимальную версию клиента в /api/health.
/// </summary>
public sealed class UpdateService
{
    private const string LatestReleaseUrl =
        "https://api.github.com/repos/MrGitSecretHub/SecureChatApp/releases/latest";
    private const string LastCheckKey = "update.last.check";
    private const string LastCheckedVersionKey = "update.last.checked.version";
    private const string LastLatestKey = "update.last.latest";
    private const long CheckIntervalSeconds = 24 * 60 * 60;
    private const int ServerRefreshIntervalSeconds = 60;

    private static readonly HttpClient Http = CreateClient();
    private readonly ApiClient _api;
    private readonly AppSession _session;
    private readonly SemaphoreSlim _cacheLock = new(1, 1);
    private bool _prompting;
    private bool _serverWarningShown;
    private bool _lastClientCheckFailed;
    private string _latestVersion = string.Empty;
    private string? _serverVersion;
    private string? _minClientVersion;
    private bool _serverVersionChecked;
    private bool _serverCheckFailed;
    private DateTime _lastServerRefreshUtc = DateTime.MinValue;
    private UpdateProgressPage? _progressPage;

    public UpdateService(ApiClient api, AppSession session)
    {
        _api = api;
        _session = session;
        try
        {
            _latestVersion = Preferences.Get(LastLatestKey, string.Empty);
        }
        catch
        {
            _latestVersion = string.Empty;
        }

        RefreshCachedClientState();
    }

    public event Action? StateChanged;

    public event Action? ProgressChanged;

    public bool IsBusy { get; private set; }

    public double Progress { get; private set; } = -1;

    public long BytesReceived { get; private set; }

    public long BytesTotal { get; private set; }

    public string BusyStage { get; private set; } = string.Empty;

    private void SetBusyState(bool busy, string stage, double progress = -1, long received = 0, long total = 0)
    {
        IsBusy = busy;
        BusyStage = stage;
        Progress = progress;
        BytesReceived = received;
        BytesTotal = total;
        try
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (IsBusy && _progressPage is { } progressPage)
                {
                    try
                    {
                        progressPage.Apply(BusyStage, Progress, BytesReceived, BytesTotal);
                    }
                    catch
                    {
                        // Страница уже могла закрываться.
                    }
                }
                ProgressChanged?.Invoke();
            });
        }
        catch
        {
            // ignore
        }
    }

    private async Task DownloadFileWithProgressAsync(string url, string path, string stage, CancellationToken cancellationToken = default)
    {
        SetBusyState(true, stage, -1, 0, 0);
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? -1;
        if (total > 0)
        {
            SetBusyState(true, stage, 0, 0, total);
        }
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var file = File.Create(path);
        var buffer = new byte[64 * 1024];
        long received = 0;
        var lastUpdate = DateTime.UtcNow;
        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken);
            if (read <= 0) break;
            await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            received += read;
            var now = DateTime.UtcNow;
            if ((now - lastUpdate).TotalMilliseconds >= 80 || (total > 0 && received >= total))
            {
                lastUpdate = now;
                var fraction = total > 0 ? Math.Clamp(received / (double)total, 0, 1) : -1;
                SetBusyState(true, stage, fraction, received, Math.Max(0, total));
            }
        }
        SetBusyState(true, stage, 1, received, total > 0 ? total : received);
    }

    private async Task CloseProgressAsync(UpdateProgressPage? progressPage)
    {
        if (ReferenceEquals(_progressPage, progressPage))
        {
            _progressPage = null;
        }
        if (progressPage is null) return;
        try
        {
            if (progressPage.Navigation.ModalStack.Contains(progressPage))
            {
                await progressPage.Navigation.PopModalAsync(false);
            }
        }
        catch
        {
            // ignore
        }
    }

    public string CurrentVersion => AppVersion.Display;

    public string LatestVersion => _latestVersion;

    public UpdateClientState ClientState { get; private set; }

    public bool IsUpdateAvailable => ClientState == UpdateClientState.UpdateAvailable;

    public bool ServerVersionKnown => !string.IsNullOrWhiteSpace(_serverVersion);

    public string? ServerVersion => _serverVersion;

    public string? MinClientVersion => _minClientVersion;

    public bool ServerVersionChecked => _serverVersionChecked;

    public bool ServerCheckFailed => _serverCheckFailed;

    /// <summary>Сервер сообщил минимальную версию новее установленного клиента.</summary>
    public bool ServerRequiresNewerClient =>
        !string.IsNullOrWhiteSpace(_minClientVersion) &&
        AppVersion.IsOlderThan(_minClientVersion);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"SecureChatApp/{AppVersion.Display}");
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    /// <summary>Автоматическая проверка при запуске (не чаще раза в сутки).</summary>
    public async Task CheckOnStartupAsync(Page page)
    {
        // Остатки прошлых обновлений (архив, распакованные файлы) не должны
        // задерживаться в кэше — чистим после запуска, когда install-скрипт уже отработал.
        _ = CleanupStaleUpdateCacheAsync();

        try
        {
            await RefreshServerInfoAsync();
        }
        catch
        {
            // Недоступность health-check не должна мешать запуску.
        }

        if (ServerRequiresNewerClient && !_serverWarningShown)
        {
            _serverWarningShown = true;
            await SafeAlertAsync(
                page,
                Loc.T("update_title", "Обновление"),
                string.Format(
                    Loc.T("version_server_requires_newer",
                        "Сервер требует версию клиента {0} или новее. Обновите приложение."),
                    _minClientVersion));
        }

        await CheckClientAsync(page, force: false);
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

    /// <summary>Проверка по кнопке в настройках — всегда, включая версию сервера.</summary>
    public async Task CheckManuallyAsync(Page page)
    {
        // Проверяем сервер параллельно: недоступность health-check не должна
        // задерживать проверку обновления клиента.
        var serverTask = RefreshServerInfoSafeAsync(force: true);
        await CheckClientAsync(page, force: true);
        await serverTask;
    }

    private async Task RefreshServerInfoSafeAsync(bool force = false)
    {
        try
        {
            await RefreshServerInfoAsync(force);
        }
        catch
        {
            // Состояние сервера не критично для проверки обновления клиента.
        }
    }

    /// <summary>
    /// Запрашивает версию сервера и минимальную поддерживаемую версию клиента.
    /// Повторные вызовы в течение минуты используют закэшированный ответ.
    /// </summary>
    public async Task RefreshServerInfoAsync(bool force = false)
    {
        if (!force &&
            DateTime.UtcNow - _lastServerRefreshUtc < TimeSpan.FromSeconds(ServerRefreshIntervalSeconds))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_session.ServerUrl))
        {
            return;
        }

        _lastServerRefreshUtc = DateTime.UtcNow;
        var info = await _api.GetServerHealthAsync(_session.ServerUrl);
        _serverVersionChecked = true;
        if (info is null)
        {
            _serverCheckFailed = true;
            NotifyStateChanged();
            return;
        }

        _serverCheckFailed = false;
        _serverVersion = string.IsNullOrWhiteSpace(info.Version) ? null : info.Version;
        _minClientVersion = string.IsNullOrWhiteSpace(info.MinClientVersion)
            ? null
            : info.MinClientVersion;
        NotifyStateChanged();
    }

    private async Task CheckClientAsync(Page page, bool force)
    {
        if (_prompting) return;

        if (!force)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var last = Preferences.Get(LastCheckKey, 0L);
            var lastVersion = Preferences.Get(LastCheckedVersionKey, string.Empty);
            // После обновления приложения проверяем сразу, не дожидаясь суток.
            if (string.Equals(lastVersion, AppVersion.Display, StringComparison.Ordinal) &&
                now - last < CheckIntervalSeconds)
            {
                RefreshCachedClientState();
                NotifyStateChanged();
                return;
            }
        }

        Preferences.Set(LastCheckKey, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Preferences.Set(LastCheckedVersionKey, AppVersion.Display);

        _prompting = true;
        try
        {
            GitHubRelease? release;
            try
            {
                release = await Http.GetFromJsonAsync<GitHubRelease>(LatestReleaseUrl);
            }
            catch
            {
                await HandleClientCheckFailureAsync(page, force);
                return;
            }

            var latest = AppVersion.ParseVersion(release?.TagName);
            if (release is null || latest is null || string.IsNullOrWhiteSpace(release.TagName))
            {
                await HandleClientCheckFailureAsync(page, force);
                return;
            }

            _lastClientCheckFailed = false;
            _latestVersion = latest.ToString(3);
            try
            {
                Preferences.Set(LastLatestKey, _latestVersion);
            }
            catch
            {
                // ignore
            }

            RefreshCachedClientState();
            NotifyStateChanged();

            if (latest <= AppVersion.Parsed)
            {
                if (force)
                {
                    await SafeAlertAsync(
                        page,
                        Loc.T("update_title", "Обновление"),
                        Loc.T("update_current", "У вас последняя версия.") + " " + AppVersion.Display);
                }
                return;
            }

            var asset = SelectAsset(release);
            if (asset?.BrowserDownloadUrl is null)
            {
                await HandleClientCheckFailureAsync(page, force);
                return;
            }

            var answer = await page.DisplayAlert(
                Loc.T("update_title", "Обновление"),
                string.Format(
                    Loc.T("update_available", "Доступна версия {0}. Скачать и установить?"),
                    _latestVersion),
                Loc.T("update_download", "Скачать"),
                Loc.T("update_later", "Позже"));
            if (!answer) return;

            await DownloadAndInstallAsync(page, asset.BrowserDownloadUrl, asset.Name!);
        }
        finally
        {
            _prompting = false;
        }
    }

    private async Task HandleClientCheckFailureAsync(Page page, bool force)
    {
        _lastClientCheckFailed = true;
        RefreshCachedClientState();
        NotifyStateChanged();
        if (force)
        {
            await SafeAlertAsync(
                page,
                Loc.T("update_title", "Обновление"),
                Loc.T("update_failed", "Не удалось проверить обновление."));
        }
    }

    private async Task SafeAlertAsync(Page page, string title, string message)
    {
        try
        {
            await page.DisplayAlert(title, message, Loc.T("common_ok", "OK"));
        }
        catch
        {
            // Диалог мог быть закрыт вместе со страницей.
        }
    }

    private void RefreshCachedClientState()
    {
        var latest = AppVersion.ParseVersion(_latestVersion);
        if (latest is not null && latest > AppVersion.Parsed)
        {
            ClientState = UpdateClientState.UpdateAvailable;
        }
        else if (_lastClientCheckFailed)
        {
            ClientState = UpdateClientState.Failed;
        }
        else if (latest is not null)
        {
            ClientState = UpdateClientState.UpToDate;
        }
        else
        {
            ClientState = UpdateClientState.Unknown;
        }
    }

    private void NotifyStateChanged()
    {
        try
        {
            MainThread.BeginInvokeOnMainThread(() => StateChanged?.Invoke());
        }
        catch
        {
            // Если приложение уже закрывается, обновлять UI не нужно.
        }
    }

    private static GitHubAsset? SelectAsset(GitHubRelease release)
    {
        var assets = release.Assets;
        if (assets is null || assets.Count == 0)
        {
            return null;
        }

        static bool HasUrl(GitHubAsset item) =>
            !string.IsNullOrWhiteSpace(item.Name) &&
            !string.IsNullOrWhiteSpace(item.BrowserDownloadUrl);

        static bool EndsWith(GitHubAsset item, string suffix) =>
            item.Name?.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) == true;

#if WINDOWS
        return assets.FirstOrDefault(item =>
            HasUrl(item) && EndsWith(item, "-win-x64.zip"));
#elif ANDROID
        // Universal APK работает и на arm64, и на x86_64 (LDPlayer/эмуляторы).
        return assets.FirstOrDefault(item =>
                   HasUrl(item) && EndsWith(item, "-universal.apk")) ??
               assets.FirstOrDefault(item =>
                   HasUrl(item) && EndsWith(item, ".apk"));
#else
        return assets.FirstOrDefault(HasUrl);
#endif
    }

    private async Task DownloadAndInstallAsync(Page page, string url, string fileName)
    {
        UpdateProgressPage? progressPage = null;
        try
        {
            progressPage = new UpdateProgressPage();
            try
            {
                await page.Navigation.PushModalAsync(progressPage, false);
            }
            catch
            {
                progressPage = null;
            }
        }
        catch
        {
            progressPage = null;
        }

        if (progressPage is not null)
        {
            _progressPage = progressPage;
            progressPage.Apply(
                Loc.T("update_downloading", "Загрузка обновления..."), -1, 0, 0);
        }

#if ANDROID
        try
        {
            var dir = Path.Combine(FileSystem.CacheDirectory, "updates");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, fileName);
            await DownloadFileWithProgressAsync(url, path, Loc.T("update_downloading", "Загрузка обновления…"));
            progressPage?.Apply(Loc.T("update_installing", "Установка обновления…"), 1, 0, 0);
            SetBusyState(true, Loc.T("update_installing", "Установка обновления…"), 1);
            await Task.Delay(350);
            await CloseProgressAsync(progressPage);
            progressPage = null;
            SetBusyState(false, string.Empty);
            InstallApk(path);
        }
        catch
        {
            SetBusyState(false, string.Empty);
            await CloseProgressAsync(progressPage);
            await SafeAlertAsync(
                page,
                Loc.T("update_title", "Обновление"),
                Loc.T("update_failed", "Не удалось скачать обновление."));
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
            await DownloadFileWithProgressAsync(url, zipPath, Loc.T("update_downloading", "Загрузка обновления…"));

            var staging = Path.Combine(dir, "app");
            var extractingText = Loc.T("update_extracting", "Распаковка обновления…");
            progressPage?.Apply(extractingText, -1, 0, 0);
            SetBusyState(true, extractingText, -1);
            await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, staging, overwriteFiles: true));

            var appDir = AppContext.BaseDirectory
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var scriptPath = Path.Combine(dir, "apply-update.ps1");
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

            var restartHint = Loc.T("update_restart_hint", "Обновление скачано. Приложение закроется и запустится снова.");
            progressPage?.Apply(restartHint, 1, 0, 0);
            SetBusyState(true, restartHint, 1);
            await Task.Delay(500);
            await CloseProgressAsync(progressPage);
            progressPage = null;
            SetBusyState(false, string.Empty);

            await page.DisplayAlert(
                Loc.T("update_title", "Обновление"),
                Loc.T("update_restart_hint", "Обновление скачано. Приложение закроется и запустится снова."),
                Loc.T("common_ok", "OK"));
            Environment.Exit(0);
        }
        catch
        {
            SetBusyState(false, string.Empty);
            await CloseProgressAsync(progressPage);
            progressPage = null;
            if (!scriptStarted)
            {
                DeleteWindowsUpdateCacheDirectoryQuietly();
                DeleteEmptyWindowsUpdatesParent();
            }

            await SafeAlertAsync(
                page,
                Loc.T("update_title", "Обновление"),
                Loc.T("update_failed", "Не удалось скачать обновление."));
        }
        finally
        {
            await CloseProgressAsync(progressPage);
            _cacheLock.Release();
        }
#else
        SetBusyState(false, string.Empty);
        await CloseProgressAsync(progressPage);
        await SafeAlertAsync(
            page,
            Loc.T("update_title", "Обновление"),
            Loc.T("update_desktop_hint", "Обновление доступно только для Windows и Android."));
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
