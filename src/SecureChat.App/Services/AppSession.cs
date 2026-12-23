using SecureChat.Core.Contracts;
using SecureChat.Core.Crypto;

namespace SecureChat.App.Services;

public sealed class AppSession
{
    public UserProfileDto? User { get; private set; }
    public IdentityKeys? Identity { get; private set; }
    public string? Token { get; private set; }
    public string? SessionId { get; private set; }

    private const string MirrorUrlKey = "rtch.mirror.url";
    private const string MirrorUseKey = "rtch.mirror.use";

    private string _primaryServerUrl = DefaultServerUrl;
    private string _mirrorServerUrl = Preferences.Get(MirrorUrlKey, string.Empty);

    /// <summary>Активная конечная точка. Basic РФ; зеркало — только ретранслятор без БД.</summary>
    public string ServerUrl => UseMirror && !string.IsNullOrWhiteSpace(_mirrorServerUrl)
        ? _mirrorServerUrl
        : _primaryServerUrl;

    public string PrimaryServerUrl => _primaryServerUrl;
    public string MirrorServerUrl => _mirrorServerUrl;
    public bool UseMirror { get; private set; } = Preferences.Get(MirrorUseKey, false);

    public bool IsAuthenticated =>
        User is not null && Identity is not null && !string.IsNullOrEmpty(Token);

    public void SetIdentity(IdentityKeys identity) => Identity = identity;

    /// <summary>Обновляет токен текущего устройства после смены пароля/отзыва сессий.</summary>
    public void UpdateToken(string token, string? sessionId = null)
    {
        Token = token;
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            SessionId = sessionId;
        }
    }

    public string Username => User?.Username ?? string.Empty;

    /// <summary>Публичный уникальный тег (@username) для упоминаний и поиска.</summary>
    public string Tag => string.IsNullOrWhiteSpace(User?.Tag) ? Username : User!.Tag!;

    public string Fingerprint => User?.Fingerprint ?? string.Empty;

    /// <summary>Локальное отображаемое имя (редактируется в профиле).</summary>
    public string Nickname { get; set; } = string.Empty;

    /// <summary>Статус: "Онлайн", "Неактивен", "Занят" и т.п.</summary>
    public string StatusMessage { get; set; } = "Онлайн";

    /// <summary>Био / описание профиля.</summary>
    public string Bio { get; set; } = string.Empty;

    /// <summary>Аватар в формате base64 (хранится локально).</summary>
    public string? AvatarBase64 { get; set; }

    /// <summary>Тёмная тема интерфейса.</summary>
    public bool IsDarkTheme { get; set; } = true;

    /// <summary>Режим темы: «Классическая», «Синяя», «Ночная синяя» и т.п. или «Системная».</summary>
    public string Theme { get; set; } = "Классическая";

    /// <summary>Акцентный цвет интерфейса (HEX). Пусто — используется акцент темы.</summary>
    public string Accent { get; set; } = string.Empty;

    /// <summary>Сохранённые пользователем темы (конструктор оформления).</summary>
    public List<CustomTheme> CustomThemes { get; set; } = new();

    /// <summary>Идентификатор активной своей темы. Пусто — используется встроенная палитра.</summary>
    public string ActiveCustomThemeId { get; set; } = string.Empty;

    /// <summary>Активная своя тема (по <see cref="ActiveCustomThemeId"/>).</summary>
    public CustomTheme? ActiveCustomTheme =>
        CustomThemes.FirstOrDefault(theme =>
            string.Equals(theme.Id, ActiveCustomThemeId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Масштаб шрифта: «Маленький», «Обычный» или «Крупный».</summary>
    public string FontScale { get; set; } = "Обычный";

    /// <summary>Плотность сообщений: «Компактная», «Обычная» или «Просторная».</summary>
    public string Density { get; set; } = "Обычная";

    /// <summary>Форма пузырей: «Скруглённая», «Мягкая» или «Прямая».</summary>
    public string BubbleShape { get; set; } = "Скруглённая";

    /// <summary>Цвет вашего имени (HEX). Пусто — используется акцент темы.</summary>
    public string NameColor { get; set; } = string.Empty;

    /// <summary>Шрифт сообщений: «Обычный», «С засечками» или «Моноширинный».</summary>
    public string MessageFont { get; set; } = "Обычный";

    /// <summary>Форма аватаров: Circle / Rounded / Square.</summary>
    public string AvatarShape { get; set; } = "Circle";

    /// <summary>Авто-ночной режим: ночью (20:00–07:00) светлая тема меняется
    /// на ночную пару, днём ночная — обратно на светлую.</summary>
    public bool AutoNightMode { get; set; } = false;

    /// <summary>Путь к картинке обоев переписки. Пусто — без обоев.</summary>
    public string WallpaperPath { get; set; } = string.Empty;

    /// <summary>Затемнять обои полупрозрачной вуалью для читабельности.</summary>
    public bool WallpaperDim { get; set; } = true;

    /// <summary>Обои для пространств: spaceId -> путь к картинке (кэш в памяти).</summary>
    public Dictionary<string, string> SpaceWallpaperPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Обои для пространств: spaceId -> затемнять вуалью (кэш в памяти).</summary>
    public Dictionary<string, bool> SpaceWallpaperDims { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private LocalStore? _localStore;
    private LocalStore LocalStore => _localStore ??= AppServices.Get<LocalStore>();

    /// <summary>Получить путь к обоям пространства (из LocalStore).</summary>
    public async Task<string?> GetSpaceWallpaperPathAsync(string spaceId)
    {
        var fromLocalStore = await LocalStore.GetSpaceWallpaperPathAsync(spaceId);
        if (!string.IsNullOrEmpty(fromLocalStore))
        {
            SpaceWallpaperPaths[spaceId] = fromLocalStore;
            return fromLocalStore;
        }
        return SpaceWallpaperPaths.TryGetValue(spaceId, out var path) ? path : string.Empty;
    }

    /// <summary>Получить флаг затемнения для пространства (из LocalStore).</summary>
    public async Task<bool> GetSpaceWallpaperDimAsync(string spaceId)
    {
        var fromLocalStore = await LocalStore.GetSpaceWallpaperDimAsync(spaceId);
        if (fromLocalStore || SpaceWallpaperDims.ContainsKey(spaceId))
        {
            return fromLocalStore || SpaceWallpaperDims.TryGetValue(spaceId, out var dim) && dim;
        }
        return SpaceWallpaperDims.TryGetValue(spaceId, out var dim2) && dim2;
    }

    /// <summary>Установить обои для пространства (в LocalStore и в кэш).</summary>
    public async Task SetSpaceWallpaperAsync(string spaceId, string path, bool dim)
    {
        SpaceWallpaperPaths[spaceId] = path;
        SpaceWallpaperDims[spaceId] = dim;
        await LocalStore.SetSpaceWallpaperAsync(spaceId, path, dim);
        NotifyAppearanceChanged();
    }

    /// <summary>Удалить обои пространства.</summary>
    public async Task RemoveSpaceWallpaperAsync(string spaceId)
    {
        SpaceWallpaperPaths.Remove(spaceId);
        SpaceWallpaperDims.Remove(spaceId);
        await LocalStore.RemoveSpaceWallpaperAsync(spaceId);
        NotifyAppearanceChanged();
    }

    /// <summary>Показывать аватары в переписке.</summary>
    public bool ShowAvatarsInChat { get; set; } = true;

    /// <summary>Показывать время у сообщений.</summary>
    public bool ShowTimestamps { get; set; } = true;

    /// <summary>Экономия ресурсов: меньше предзагрузки медиа и анимаций.</summary>
    private bool _lowResourceMode = Preferences.Get("perf.lowResource", false);
    public bool LowResourceMode
    {
        get => _lowResourceMode;
        set
        {
            if (_lowResourceMode == value) return;
            _lowResourceMode = value;
            Preferences.Set("perf.lowResource", value);
        }
    }

    /// <summary>Компактный список чатов (без превью последнего сообщения).</summary>
    public bool CompactSidebar { get; set; } = false;

    /// <summary>Сигнал об изменении оформления — интерфейс перерисовывается сразу.</summary>
    public event Action? AppearanceChanged;

    public void NotifyAppearanceChanged() => AppearanceChanged?.Invoke();

    /// <summary>Скрывать статус онлайн от собеседников.</summary>
    public bool HideOnlineStatus { get; set; } = false;

    /// <summary>Скрывать факт прочтения сообщений.</summary>
    public bool HideReadReceipts { get; set; } = false;

    /// <summary>Показывать собеседникам, что вы печатаете.</summary>
    public bool ShowTypingStatus { get; set; } = true;

    /// <summary>Показывать текст сообщения в уведомлениях.</summary>
    public bool ShowNotificationPreview { get; set; } = true;

    /// <summary>Звук уведомления при получении нового сообщения.</summary>
    public bool SoundsEnabled { get; set; } = true;

    /// <summary>Глобально выключить уведомления (в т.ч. из меню трея).</summary>
    public bool NotificationsEnabled { get; set; } = true;

    /// <summary>Выбранный рингтон уведомлений: «system» или идентификатор
    /// одного из встроенных тонов (Ringtones.All).</summary>
    public string RingtoneId { get; set; } = Ringtones.DefaultId;

    /// <summary>Встроенный рингтон входящего звонка (CallRingtones.Ids).</summary>
    public string CallRingtoneId { get; set; } = CallRingtones.DefaultId;

    /// <summary>Принимать сообщения только от контактов.</summary>
    public bool AcceptOnlyFromContacts { get; set; } = false;

    /// <summary>Генерировать превью ссылок (Open Graph). Включено по умолчанию:
    /// внимание, владелец сайта увидит IP устройства, которое открыло чат.</summary>
    public bool LinkPreviewEnabled { get; set; } = true;

    /// <summary>Заблокированные пользователи (имена пользователей).</summary>
    public List<string> BlockedUsernames { get; set; } = new();

    /// <summary>Автозагрузка вложений: «Всегда», «По Wi-Fi» или «Никогда».</summary>
    public string AutoDownloadMedia { get; set; } = MediaAutoDownload.Wifi;

    /// <summary>Выбранная вкладка списка чатов: «Все», «Непрочитанные», «Без звука», «Архив».</summary>
    public string ChatFolder { get; set; } = ChatFolders.All;

    /// <summary>Разрешена ли автозагрузка вложений при текущем подключении.</summary>
    public bool IsAutoDownloadAllowed => MediaAutoDownload.IsAllowed(AutoDownloadMedia);

    public bool IsBlocked(string username) =>
        BlockedUsernames.Any(name => string.Equals(name, username, StringComparison.OrdinalIgnoreCase));

    /// <summary>Транспорт подключения: «Авто», «SignalR» или «TCP».</summary>
    public string TransportMode { get; set; } = "Авто";

    /// <summary>Порт TCP-сервера чата.</summary>
    public int TcpPort { get; set; } = 5444;

    /// <summary>
    /// Хост TCP-туннеля (например, домен Playit). Пусто — использовать хост
    /// из адреса сервера (локальная сеть).
    /// </summary>
    public string TcpHost { get; set; } = string.Empty;

    /// <summary>Прокси-сервер (http://host:port). Пусто — системный прокси игнорируется.</summary>
    public string ProxyUrl { get; set; } = string.Empty;

    /// <summary>Сессия восстановлена без сервера, по локальному профилю.</summary>
    public bool RestoredOffline { get; set; }

    public static string DefaultServerUrl
    {
        get
        {
#if ANDROID
            // Локальная отладка на эмуляторе — HTTP; на устройстве сервер
            // поднимается по HTTPS с LAN-сертификатом, доверенным приложению.
            return "https://10.0.2.2:5443";
#else
            return "https://localhost:5443";
#endif
        }
    }

    /// <summary>Применить публичный профиль текущего пользователя, пришедший с другого устройства.</summary>
    public void ApplyProfileFromServer(UserProfileDto profile)
    {
        if (User is null || !string.Equals(User.Id, profile.Id, StringComparison.Ordinal))
        {
            return;
        }

        User.Nickname = profile.Nickname ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(profile.Tag))
        {
            User.Tag = profile.Tag;
        }

        User.Bio = profile.Bio ?? string.Empty;
        User.StatusMessage = profile.StatusMessage ?? "Онлайн";
        User.StatusText = profile.StatusText ?? string.Empty;
        User.StatusExpiresAtUnixMs = profile.StatusExpiresAtUnixMs;
        if (profile.AvatarBase64 is not null)
        {
            User.AvatarBase64 = profile.AvatarBase64;
            AvatarBase64 = profile.AvatarBase64;
        }
        if (profile.CoverBase64 is not null)
        {
            User.CoverBase64 = profile.CoverBase64;
        }

        Nickname = User.Nickname;
        Bio = User.Bio;
        StatusMessage = User.StatusMessage;
    }

    public void SignIn(AuthResponse auth, IdentityKeys identity, string serverUrl)
    {
        User = auth.User;
        Identity = identity;
        Token = auth.Token;
        SessionId = auth.SessionId;
        _primaryServerUrl = NormalizeServerUrl(serverUrl);
        // Выбор точки подключения запоминается между запусками.
        UseMirror = Preferences.Get(MirrorUseKey, false) &&
                    !string.IsNullOrWhiteSpace(_mirrorServerUrl);
        // Профиль с сервера — источник аватара и публичных данных для всех экранов.
        AvatarBase64 = auth.User?.AvatarBase64 ?? string.Empty;
        Nickname = auth.User?.Nickname ?? string.Empty;
        Bio = auth.User?.Bio ?? string.Empty;
        StatusMessage = auth.User?.StatusMessage ?? "Онлайн";
        if (User is not null && string.IsNullOrWhiteSpace(User.Tag))
        {
            User.Tag = User.Username;
        }
        RestoredOffline = false;
    }

    /// <summary>Задаёт зарубежное зеркало (ретранслятор). Пустая строка — зеркало выключено.</summary>
    public void SetMirror(string? serverUrl)
    {
        _mirrorServerUrl = string.IsNullOrWhiteSpace(serverUrl)
            ? string.Empty
            : NormalizeServerUrl(serverUrl);
        Preferences.Set(MirrorUrlKey, _mirrorServerUrl);

        if (string.IsNullOrWhiteSpace(_mirrorServerUrl))
        {
            UseMirror = false;
            Preferences.Set(MirrorUseKey, false);
        }
    }

    public void UsePrimaryEndpoint()
    {
        UseMirror = false;
        Preferences.Set(MirrorUseKey, false);
    }

    public void UseMirrorEndpoint()
    {
        if (string.IsNullOrWhiteSpace(_mirrorServerUrl))
        {
            return;
        }
        UseMirror = true;
        Preferences.Set(MirrorUseKey, true);
    }

    public void SignOut()
    {
        AvatarImageCache.Clear();
        User = null;
        Identity = null;
        Token = null;
        SessionId = null;
    }

    public static string NormalizeServerUrl(string value) => HostAddress.Normalize(value);

    public static bool IsValidServerUrl(string value) =>
        Uri.TryCreate(NormalizeServerUrl(value), UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && !string.IsNullOrWhiteSpace(uri.Host);
}
