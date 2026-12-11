using System.Security.Cryptography;
using System.Text;
using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;
using SecureChat.Core.Serialization;

namespace SecureChat.App.Services;

/// <summary>
/// Перенос истории между устройствами через сервер.
/// Архив шифруется паролем аккаунта на устройстве (PBKDF2 + AES-GCM),
/// сервер хранит только шифротекст и не может его прочитать.
/// </summary>
public sealed class HistorySyncService
{
    private readonly ApiClient _api;
    private readonly AppSession _session;
    private readonly LocalStore _store;

    public HistorySyncService(ApiClient api, AppSession session, LocalStore store)
    {
        _api = api;
        _session = session;
        _store = store;
    }

    private bool CanSync => _session.IsAuthenticated && !string.IsNullOrWhiteSpace(_session.Token);

    public Task<HistoryBackupInfo> GetInfoAsync(CancellationToken cancellationToken = default)
    {
        RequireSignedIn();
        return _api.GetHistoryInfoAsync(
            _session.ServerUrl, _session.Token!, cancellationToken);
    }

    /// <summary>Собирает историю, шифрует паролем и выгружает на сервер.</summary>
    public async Task<HistoryBackupInfo> UploadAsync(
        string password,
        CancellationToken cancellationToken = default)
    {
        RequireSignedIn();
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidOperationException("Введите пароль аккаунта.");
        }

        var archive = await _store.ExportHistoryAsync(
            _session.Username, AppVersion.Display);

        // PBKDF2 на 210 000 итераций и сериализация всей истории — секунды
        // работы. Выполняем в пуле, иначе интерфейс замирает.
        var bytes = await Task.Run(() =>
        {
            var json = ChatJson.Serialize(archive);
            var sealedPayload = KeyBackupCrypto.Encrypt(json, password);
            return Encoding.UTF8.GetBytes(sealedPayload);
        }, cancellationToken);

        return await _api.UploadHistoryAsync(
            _session.ServerUrl, _session.Token!, bytes, cancellationToken);
    }

    /// <summary>Скачивает архив, расшифровывает и сливает с локальной историей.</summary>
    public async Task<HistoryImportResult> DownloadAsync(
        string password,
        CancellationToken cancellationToken = default)
    {
        RequireSignedIn();
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidOperationException("Введите пароль аккаунта.");
        }

        var bytes = await _api.DownloadHistoryAsync(
            _session.ServerUrl, _session.Token!, cancellationToken);
        if (bytes is null || bytes.Length == 0)
        {
            throw new InvalidOperationException("На сервере нет резервной копии истории.");
        }

        string json;
        try
        {
            json = await Task.Run(
                () => KeyBackupCrypto.Decrypt(Encoding.UTF8.GetString(bytes), password),
                cancellationToken);
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException("Неверный пароль или повреждённая копия.");
        }

        var archive = ChatJson.Deserialize<HistoryArchive>(json)
            ?? throw new InvalidOperationException("Архив истории пуст или повреждён.");

        if (!string.IsNullOrWhiteSpace(archive.Username) &&
            !string.Equals(archive.Username, _session.Username, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Копия принадлежит другому аккаунту.");
        }

        return await _store.ImportHistoryAsync(archive);
    }

    public Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        RequireSignedIn();
        return _api.DeleteHistoryAsync(
            _session.ServerUrl, _session.Token!, cancellationToken);
    }

    private void RequireSignedIn()
    {
        if (!CanSync)
        {
            throw new InvalidOperationException("Нужно войти в аккаунт.");
        }
    }
}
