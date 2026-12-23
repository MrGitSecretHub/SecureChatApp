using SecureChat.App.Services;
using System.Collections.Concurrent;
using System.ComponentModel;

namespace SecureChat.App.Views;

/// <summary>
/// Модель чата для боковой панели (список переписок).
/// </summary>
public sealed class ConversationVm : INotifyPropertyChanged
{
    private bool _isSelected;
    private string _lastMessage = string.Empty;
    private string _timeText = string.Empty;
    private string _unreadText = string.Empty;
    private bool _hasUnread;
    private bool _keysChanged;
    private ImageSource? _avatarSource;
    private string? _avatarBase64;
    private string _onlineStatus = "Онлайн";
    private string _onlineStatusColor = string.Empty;
    private bool _isArchived;
    private bool _isMuted;
    private bool _isProtected;
    private string _nickname = string.Empty;
    private string _tag = string.Empty;
    private string _localAlias = string.Empty;
    private string _localNote = string.Empty;
    private bool _isFavorite;
    private bool _isPinned;

    public event PropertyChangedEventHandler? PropertyChanged;

    // Один и тот же аватар не декодируем заново при каждом обновлении списка.
    private static readonly ConcurrentDictionary<string, ImageSource> AvatarCache = new(StringComparer.Ordinal);

    private static ImageSource? GetAvatar(string base64)
    {
        try
        {
            return AvatarCache.GetOrAdd(base64, static b =>
                SafeImageSource.FromStream(() => new MemoryStream(Convert.FromBase64String(b))));
        }
        catch { return null; }
    }
    public required string Username { get; init; }
    public string LastMessage
    {
        get => _lastMessage;
        set => Set(ref _lastMessage, value, nameof(LastMessage));
    }
    public string TimeText
    {
        get => _timeText;
        set => Set(ref _timeText, value, nameof(TimeText));
    }
    public string UnreadText
    {
        get => _unreadText;
        set => Set(ref _unreadText, value, nameof(UnreadText));
    }
    public bool HasUnread
    {
        get => _hasUnread;
        set
        {
            var changed = _hasUnread != value;
            Set(ref _hasUnread, value, nameof(HasUnread));
            if (changed)
            {
                Notify(nameof(NameWeight));
                Notify(nameof(PreviewColor));
                Notify(nameof(UnreadBadgeColor));
                Notify(nameof(UnreadTextColor));
            }
        }
    }
    public bool KeysChanged
    {
        get => _keysChanged;
        set => Set(ref _keysChanged, value, nameof(KeysChanged));
    }
    public string Initial { get; init; } = "?";
    public Color AvatarColor { get; init; } = Colors.CornflowerBlue;
    public ImageSource? AvatarSource
    {
        get => _avatarSource;
        set => Set(ref _avatarSource, value, nameof(AvatarSource));
    }
    public string? AvatarBase64
    {
        get => _avatarBase64;
        set => Set(ref _avatarBase64, value, nameof(AvatarBase64));
    }

    public float AvatarCornerRadius
    {
        get
        {
            var shape = AppServices.Get<AppSession>().AvatarShape;
            return shape switch { "Rounded" => 10f, "Square" => 0f, _ => 25f };
        }
    }
    public string OnlineStatus
    {
        get => _onlineStatus;
        set => Set(ref _onlineStatus, value, nameof(OnlineStatus));
    }
    public string OnlineStatusColor
    {
        get => _onlineStatusColor;
        set
        {
            var changed = _onlineStatusColor != value;
            Set(ref _onlineStatusColor, value, nameof(OnlineStatusColor));
            if (changed) Notify(nameof(PresenceColor));
        }
    }
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value, nameof(IsSelected));
    }
    public bool IsArchived
    {
        get => _isArchived;
        set => Set(ref _isArchived, value, nameof(IsArchived));
    }
    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            var changed = _isMuted != value;
            Set(ref _isMuted, value, nameof(IsMuted));
            if (changed)
            {
                Notify(nameof(UnreadBadgeColor));
                Notify(nameof(UnreadTextColor));
            }
        }
    }
    public bool IsProtected
    {
        get => _isProtected;
        set => Set(ref _isProtected, value, nameof(IsProtected));
    }

    /// <summary>Отображаемое имя собеседника из публичного профиля.</summary>
    public string Nickname
    {
        get => _nickname;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_nickname, next, StringComparison.Ordinal))
            {
                return;
            }

            _nickname = next;
            Notify(nameof(Nickname));
            Notify(nameof(DisplayName));
        }
    }

    /// <summary>Публичный уникальный тег (@username) для упоминаний и поиска.</summary>
    public string Tag
    {
        get => _tag;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_tag, next, StringComparison.Ordinal))
            {
                return;
            }

            _tag = next;
            Notify(nameof(Tag));
            Notify(nameof(DisplayName));
            Notify(nameof(PublicTag));
        }
    }

    /// <summary>Локальное имя контакта (видно только на этом устройстве).</summary>
    public string LocalAlias
    {
        get => _localAlias;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_localAlias, next, StringComparison.Ordinal))
            {
                return;
            }

            _localAlias = next;
            Notify(nameof(LocalAlias));
            Notify(nameof(DisplayName));
        }
    }

    /// <summary>Локальная заметка о контакте (видна только на этом устройстве).</summary>
    public string LocalNote
    {
        get => _localNote;
        set => Set(ref _localNote, value ?? string.Empty, nameof(LocalNote));
    }

    /// <summary>Контакт отмечен звёздочкой в локальном списке контактов.</summary>
    public bool IsFavorite
    {
        get => _isFavorite;
        set => Set(ref _isFavorite, value, nameof(IsFavorite));
    }

    public bool IsPinned
    {
        get => _isPinned;
        set => Set(ref _isPinned, value, nameof(IsPinned));
    }

    /// <summary>Имя в списке чатов: локальное имя, иначе ник, иначе @тег, иначе логин.</summary>
    public string DisplayName => (IsPinned ? "📌 " : string.Empty) + (string.Equals(Username, ChatManager.SelfChatUsername, StringComparison.OrdinalIgnoreCase)
        ? Username
        : !string.IsNullOrWhiteSpace(_localAlias)
            ? _localAlias
            : !string.IsNullOrWhiteSpace(_nickname)
                ? _nickname
                : !string.IsNullOrWhiteSpace(_tag)
                    ? "@" + _tag
                    : Username);

    /// <summary>Публичный тег с @ (fallback на логин).</summary>
    public string PublicTag => "@" + (string.IsNullOrWhiteSpace(_tag) ? Username : _tag);

    /// <summary>Имя жирное, если есть непрочитанные сообщения.</summary>
    public FontAttributes NameWeight => HasUnread
        ? FontAttributes.Bold
        : FontAttributes.None;

    /// <summary>Превью не тускнеет, пока есть непрочитанные.</summary>
    public Color PreviewColor => HasUnread
        ? Res("TextPrimary")
        : Res("TextMuted");

    /// <summary>Счётчик непрочитанных: у приглушённых чатов — нейтральный серый.</summary>
    public Color UnreadBadgeColor => IsMuted ? Res("SurfaceHover") : Res("Accent");

    public Color UnreadTextColor => IsMuted ? Res("TextSecondary") : Res("AccentText");

    /// <summary>Отсутствие данных о присутствии — серый, а не зелёный.</summary>
    public Color PresenceColor
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_onlineStatusColor))
            {
                try { return Color.FromArgb(_onlineStatusColor); }
                catch { }
            }

            return Res("OfflineDot");
        }
    }

    public Color InitialColor => Res("AccentText");

    private static Color Res(string key) =>
        (Color)Application.Current!.Resources[key];

    private void Notify(string property) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

    public static ConversationVm From(StoredConversation source) => new()
    {
        Username = source.Username,
        LastMessage = string.IsNullOrWhiteSpace(source.LastMessage)
            ? Loc.T("vs_nomessages", "Нет сообщений")
            : MessagePreview.Build(source.LastMessage, 80),
        HasUnread = source.UnreadCount > 0,
        UnreadText = source.UnreadCount > 99 ? "99+" : source.UnreadCount.ToString(),
        KeysChanged = source.KeysChanged,
        IsArchived = source.IsArchived,
        IsMuted = source.IsMuted,
        IsProtected = source.IsProtected,
        Nickname = source.Nickname,
        Tag = source.Tag,
        LocalAlias = source.LocalAlias,
        LocalNote = source.LocalNote,
        IsFavorite = source.IsFavorite,
        AvatarColor = ContactAvatar.ColorFor(source.Username),
        Initial = string.IsNullOrWhiteSpace(source.Username)
            ? "?"
            : source.Username[..1].ToUpperInvariant(),
        AvatarSource = !string.IsNullOrEmpty(source.AvatarBase64)
            ? GetAvatar(source.AvatarBase64)
            : null,
        AvatarBase64 = source.AvatarBase64,
        TimeText = FormatTime(source.LastMessageAtUnixMs),
        OnlineStatus = SecureChat.App.Services.PresenceText.Format(source.LastSeenUnixMs),
        OnlineStatusColor = source.OnlineStatusColor ?? string.Empty
    };

    /// <summary>
    /// Обновляет строку списка на месте, не пересоздавая CollectionView.
    /// Так входящее сообщение не сбрасывает позицию и выделение.
    /// </summary>
    public void UpdateFrom(StoredConversation source)
    {
        var lastMessage = string.IsNullOrWhiteSpace(source.LastMessage)
            ? Loc.T("vs_nomessages", "Нет сообщений")
            : MessagePreview.Build(source.LastMessage, 80);
        var time = FormatTime(source.LastMessageAtUnixMs);
        var unread = source.UnreadCount > 99 ? "99+" : source.UnreadCount.ToString();
        var online = SecureChat.App.Services.PresenceText.Format(source.LastSeenUnixMs);
        var onlineColor = source.OnlineStatusColor ?? string.Empty;
        var avatarSource = !string.IsNullOrEmpty(source.AvatarBase64)
            ? GetAvatar(source.AvatarBase64)
            : null;

        Set(ref _lastMessage, lastMessage, nameof(LastMessage));
        Set(ref _timeText, time, nameof(TimeText));
        Set(ref _unreadText, unread, nameof(UnreadText));
        HasUnread = source.UnreadCount > 0;
        Set(ref _keysChanged, source.KeysChanged, nameof(KeysChanged));
        Set(ref _avatarSource, avatarSource, nameof(AvatarSource));
        Set(ref _avatarBase64, source.AvatarBase64, nameof(AvatarBase64));
        Set(ref _onlineStatus, online, nameof(OnlineStatus));
        Set(ref _onlineStatusColor, onlineColor, nameof(OnlineStatusColor));
        Set(ref _isArchived, source.IsArchived, nameof(IsArchived));
        IsMuted = source.IsMuted;
        Nickname = source.Nickname;
        Tag = source.Tag;
        LocalAlias = source.LocalAlias;
        LocalNote = source.LocalNote;
        IsFavorite = source.IsFavorite;
    }

    private void Set<T>(ref T field, T value, string property)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }

    /// <summary>Компактное время списка: сегодня — ЧЧ:мм, вчера, дни недели, дата.</summary>
    public static string FormatTime(long unixMs)
    {
        if (unixMs <= 0) return string.Empty;

        var time = DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime();
        var today = DateTimeOffset.Now.Date;
        var day = time.Date;

        if (day == today) return time.ToString("HH:mm");
        if (day == today.AddDays(-1)) return Loc.T("time_yesterday", "вчера");
        if ((today - day).TotalDays < 7)
        {
            return day.ToString("ddd", Loc.Culture);
        }
        return day.ToString("d.MM.yy", Loc.Culture);
    }
}
