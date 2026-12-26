using SecureChat.App.Pages;
using SecureChat.App.Services;
using SecureChat.Core.Serialization;
#if WINDOWS
using Microsoft.Win32;
using SecureChat.App.WinUI;
#endif

namespace SecureChat.App;

public partial class App : Application
{
    private const string ThemeKey = "ui.theme";
    private const string AccentKey = "ui.accent";
    private const string FontKey = "ui.fontScale";
    private const string DensityKey = "ui.density";
    private const string NameColorKey = "ui.nameColor";
    private const string MessageFontKey = "ui.msgFont";
    private const string AutoNightKey = "ui.autoNight";
    private const string AvatarShapeKey = "ui.avatarShape";
    private const string NotificationsEnabledKey = "ui.notificationsEnabled";
    private static Window? _trayWindow;
    private const string WallpaperKey = "ui.wallpaper";
    private const string WallpaperDimKey = "ui.wallpaperDim";
    private const string TcpHostKey = "net.tcpHost";
    private const string TcpPortKey = "net.tcpPort";
    private const string TransportKey = "net.transport";
    private const string ProxyKey = "net.proxy";
    private const string CustomThemesKey = "ui.customThemes";
    private const string ActiveCustomThemeKey = "ui.activeCustomTheme";

    public sealed record PendingLinkData(
        string? InviteToken,
        string? Username,
        DeepLinkTarget? Target,
        string? InvalidRaw,
        CallLinkInfo? CallLink = null);

    public static string? PendingInviteToken { get; private set; }
    public static string? PendingChatUsername { get; private set; }
    public static DeepLinkTarget? PendingTarget { get; private set; }
    public static string? PendingInvalidLink { get; private set; }
    public static CallLinkInfo? PendingCallLink { get; private set; }
    public static event Action? PendingLinkChanged;

    public static bool HasPendingLink =>
        !string.IsNullOrWhiteSpace(PendingInviteToken) ||
        !string.IsNullOrWhiteSpace(PendingChatUsername) ||
        PendingTarget is not null ||
        PendingCallLink is not null ||
        !string.IsNullOrWhiteSpace(PendingInvalidLink);

    /// <summary>Разбирает входящую ссылку securechat:// или https://.../invite|u/...</summary>
    public static bool HandleIncomingLink(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var text = raw.Trim();
        PendingInviteToken = null;
        PendingChatUsername = null;
        PendingTarget = null;
        PendingCallLink = null;
        PendingInvalidLink = null;

        if (DeepLink.TryParseCallLink(text, out var callLink) && callLink is not null)
        {
            PendingCallLink = callLink;
        }
        else if (DeepLink.TryParseInviteToken(text, out var token))
        {
            PendingInviteToken = token;
        }
        else if (DeepLink.TryParseUserLink(text, out var username))
        {
            PendingChatUsername = username;
        }
        else if (Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
                 DeepLink.TryParse(uri, out var target) &&
                 target is not null)
        {
            PendingTarget = target;
        }
        else if (text.StartsWith("securechat://", StringComparison.OrdinalIgnoreCase))
        {
            PendingInvalidLink = text;
        }
        else
        {
            return false;
        }

        MainThread.BeginInvokeOnMainThread(() => PendingLinkChanged?.Invoke());
        return true;
    }

    public static PendingLinkData? TakePendingLink()
    {
        var data = new PendingLinkData(
            PendingInviteToken,
            PendingChatUsername,
            PendingTarget,
            PendingInvalidLink,
            PendingCallLink);
        PendingInviteToken = null;
        PendingChatUsername = null;
        PendingTarget = null;
        PendingCallLink = null;
        PendingInvalidLink = null;
        return data;
    }

    private static readonly object ShareSync = new();
    private static List<SharedIncomingFile>? _pendingSharedFiles;

    /// <summary>Появились файлы, отправленные в SecureChat из другого приложения.</summary>
    public static event Action? PendingShareChanged;

    public static bool HasPendingShare
    {
        get { lock (ShareSync) return _pendingSharedFiles is { Count: > 0 }; }
    }

    public static void HandleIncomingShare(IEnumerable<SharedIncomingFile> files)
    {
        var list = files.Where(file => file.Bytes.Length > 0).ToList();
        if (list.Count == 0)
        {
            return;
        }

        lock (ShareSync)
        {
            _pendingSharedFiles = list;
        }
        MainThread.BeginInvokeOnMainThread(() => PendingShareChanged?.Invoke());
    }

    public static IReadOnlyList<SharedIncomingFile>? TakePendingShare()
    {
        lock (ShareSync)
        {
            var result = _pendingSharedFiles;
            _pendingSharedFiles = null;
            return result;
        }
    }

    /// <summary>Пресеты акцентного цвета в духе Telegram / Discord / Signal.</summary>
    public static readonly (string Name, string Color)[] AccentPresets =
    {
        ("Discord", "#5865F2"),
        ("Telegram", "#0088CC"),
        ("Signal", "#3BA55D"),
        ("Фиолетовый", "#8B5CF6"),
        ("Красный", "#ED4245"),
        ("Оранжевый", "#FAA81A")
    };

    public App()
    {
        InitializeComponent();

        // Расшифрованные временные копии одноразовых вложений не должны
        // переживать перезапуск приложения (например, если процесс убили).
        SafeMediaPath.ClearViewOnceCache();

        // Падения на физическом устройстве без adb: стек пишется в файл,
        // который можно открыть или отправить из настроек.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            CrashLog.Write(e.ExceptionObject as Exception
                ?? new Exception("Unhandled non-exception object"));
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write(e.Exception);
            e.SetObserved();
        };

        // Словарь локализации — синхронно, без обращения к хранилищу,
        // чтобы не блокировать запуск. Сохранённый язык восстановим позже.
        AppServices.Get<LocalizationService>().InitializeDefault();

        ApplyAppearance();
        _ = LoadAppearanceAsync();
        _ = AppServices.Get<LocalizationService>().RestoreAsync();
        EnsureAutoNightTimer();

        // Звук уведомлений: подписка на уровне приложения, поэтому сигнал
        // слышен на любой странице, а не только в списке чатов.
        AppServices.Get<ChatManager>().IncomingMessage += OnIncomingMessage;
        AppServices.Get<NotificationService>().Activated += OnNotificationActivated;

        // Упоминания @ в пространствах: системное уведомление или звук
        // независимо от того, какие страницы открыты.
        AppServices.Get<SpaceMentionNotifier>();

        // Отложенные сообщения: сброс при запуске и возврате в передний план.
        _ = ScheduledMessageSender.FlushInBackgroundAsync();
        AppLifecycle.EnteredForeground += () => _ = ScheduledMessageSender.FlushInBackgroundAsync();

        // Блокировка PIN-кодом при сворачивании/возврате в приложение.
        AppLockService.Initialize();
        AppLifecycle.EnteredBackground += () =>
            _ = AppServices.Get<LocalStore>().FlushAsync();

        // Входящие WebRTC-звонки.
        AppServices.Get<CallService>().Initialize();

        // Отложенные посты пространств: таймер проверяет очередь и отправляет
        // посты, чьё время пришло.
        AppServices.Get<SecureChat.App.Scheduling.ScheduledPostService>().Start();
    }

    private static async void OnIncomingMessage(StoredMessage message, string username)
    {
        try
        {
            var session = AppServices.Get<AppSession>();

            if (!session.NotificationsEnabled) return;

            var chatManager = AppServices.Get<ChatManager>();

            // Скрытые чаты не должны себя выдавать уведомлениями и звуком.
            if (chatManager.IsConversationHidden(username))
            {
                return;
            }

            // В «беззвучном» чате не показываем ни звук, ни уведомление.
            if (chatManager.IsConversationMuted(username))
            {
                return;
            }

            // Расписание «Не беспокоить»: без звука/уведомлений; при настроенном
            // автоответе один раз за окно отвечаем собеседнику (не на голоса опросов).
            if (DndScheduleService.IsSuppressedFor(username))
            {
                if (DndScheduleService.ShouldAutoReply(username) &&
                    !string.Equals(message.Kind, SecureChat.Core.Contracts.MessageKinds.PollVote, StringComparison.Ordinal))
                {
                    _ = DndScheduleService.MaybeSendAutoReplyAsync(username, message.Text);
                }
                return;
            }

            // Ключевые слова: уведомляем только если сообщение им соответствует.
            if (!AppServices.Get<NotificationRulesService>()
                    .ShouldNotify(username, message.Text))
            {
                return;
            }

            var isAndroidBackground =
                DeviceInfo.Platform == DevicePlatform.Android && !AppLifecycle.IsForeground;

            if (isAndroidBackground)
            {
                var previewSource = message.IsOnce
                    ? Loc.T("view_once_preview", "👁 Одноразовое сообщение")
                    : chatManager.IsConversationProtected(username)
                        ? Loc.T("protected_chat_preview", "🔒 Защищённый чат")
                        : message.Text;
                var preview = session.ShowNotificationPreview
                    ? MessagePreview.Build(previewSource)
                    : "Новое сообщение";

                var unread = 1;
                var conversation = await AppServices.Get<ChatManager>()
                    .GetConversationAsync(username);
                if (conversation is not null)
                {
                    unread = Math.Max(1, conversation.UnreadCount);
                }

                // Отмечаем локальное уведомление, чтобы foreground push-служба
                // не показывала дубль для того же сообщения.
                try
                {
                    File.WriteAllText(
                        Path.Combine(FileSystem.AppDataDirectory, "securechat.last.local.notify"),
                        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString());
                }
                catch { }

                if (AppServices.Get<NotificationService>()
                    .ShowNotification(
                        username,
                        preview,
                        username,
                        unread,
                        silent: !session.SoundsEnabled))
                {
                    // Системное уведомление само проигрывает звук — не дублируем.
                    return;
                }
            }

            if (session.SoundsEnabled)
            {
                AppServices.Get<SoundService>().PlayNotification();
            }
        }
        catch
        {
            // Сбой уведомления не должен влиять на доставку сообщений.
        }
    }

    private static void OnNotificationActivated(string username)
    {
        if (DeviceInfo.Platform == DevicePlatform.WinUI)
        {
            // На Windows навигацией занимается DesktopMainPage.
            return;
        }

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            var notifications = AppServices.Get<NotificationService>();
            var shell = Shell.Current;
            if (shell is null)
            {
                notifications.RememberPendingUsername(username);
                return;
            }

            notifications.ConsumePendingUsername();
            await shell.Navigation.PushAsync(new ChatPage(username));
        });
    }

    /// <summary>Применяет оформление: тему, акцентный цвет и масштаб шрифта.
    /// Цвета и размеры подставляются через DynamicResource, поэтому интерфейс
    /// перекрашивается сразу, без перезапуска.</summary>
    /// <param name="extraOverrides">Дополнительные цвета поверх темы — черновик
    /// конструктора оформления (живой предпросмотр).</param>
    /// <param name="baseThemeOverride">Встроенная тема-основа вместо выбранной
    /// пользователем (предпросмотр своей темы).</param>
    public static void ApplyAppearance(
        IReadOnlyDictionary<string, string>? extraOverrides = null,
        string? baseThemeOverride = null)
    {
        var res = Application.Current?.Resources;
        if (res is null)
        {
            return;
        }

        var session = AppServices.Get<AppSession>();
        var palette = ResolvePalette(EffectiveTheme(session, baseThemeOverride));
        session.IsDarkTheme = palette.IsDark;

        res["PageBackground"] = palette.PageBackgroundColor;
        res["Surface"] = palette.SurfaceColor;
        res["SurfaceAlt"] = palette.SurfaceAltColor;
        res["SurfaceHover"] = palette.SurfaceHoverColor;
        res["BorderColor"] = palette.BorderColorValue;
        res["BorderHover"] = palette.BorderHoverColor;
        res["TextPrimary"] = palette.TextPrimaryColor;
        res["TextSecondary"] = palette.TextSecondaryColor;
        res["TextMuted"] = palette.TextMutedColor;
        res["TextDisabled"] = palette.TextDisabledColor;
        res["Muted"] = palette.TextMutedColor;
        res["Success"] = palette.SuccessColor;
        res["SuccessSoft"] = palette.SuccessColor.WithAlpha(0x22 / 255f);
        res["Danger"] = palette.DangerColor;
        res["DangerSoft"] = palette.DangerColor.WithAlpha(0x22 / 255f);
        res["Warning"] = palette.WarningColor;
        res["MessageThem"] = palette.MessageThemColor;
        res["MessageThemText"] = palette.MessageThemTextColor;
        res["UnreadDot"] = palette.UnreadDotColor;
        res["OnlineDot"] = palette.OnlineDotColor;
        res["OfflineDot"] = palette.TextDisabledColor;

        ApplyAccent(res, session.Accent, palette);
        ApplyCustomTheme(res, session);
        ApplyColorOverrides(res, extraOverrides);
        ApplyDerivedTokens(res, palette);
        ApplyFontScale(res, session.FontScale);
        ApplyDensity(res, session.Density);
        ApplyBubbleShape(res, session.BubbleShape);

        try
        {
            if (Shell.Current is { } shell)
            {
                Shell.SetBackgroundColor(shell, (Color)res["Surface"]);
                Shell.SetForegroundColor(shell, (Color)res["TextPrimary"]);
                Shell.SetTitleColor(shell, (Color)res["TextPrimary"]);
                Shell.SetDisabledColor(shell, (Color)res["TextDisabled"]);
                Shell.SetUnselectedColor(shell, (Color)res["TextMuted"]);
            }
        }
        catch
        {
            // Цвета оболочки — best-effort до создания Shell.
        }

        res["ShowAvatars"] = session.ShowAvatarsInChat;
        res["ShowTimestamps"] = session.ShowTimestamps;
        res["SidebarPreviewVisible"] = !session.CompactSidebar;

        // Цвет вашего имени: настройка или акцент темы (в том числе переопределённый
        // в своей теме). Виден в пространствах (имя автора) — как «Your name color»
        // в Telegram.
        res["SenderNameColor"] = string.IsNullOrWhiteSpace(session.NameColor)
            ? (Color)res["Accent"]
            : ParseColor(session.NameColor, palette.Accent);

        // Шрифт текста сообщений (стили MessageTextMe/Them читают через
        // DynamicResource): обычный / с засечками / моноширинный.
        var isWindows = DeviceInfo.Platform == DevicePlatform.WinUI;
        var isAndroid = DeviceInfo.Platform == DevicePlatform.Android;
        res["FontFamilyMessage"] = session.MessageFont switch
        {
            "serif" or "С засечками" => isWindows ? "Georgia" : isAndroid ? "serif" : "Georgia",
            "mono" or "Моноширинный" => isWindows ? "Consolas" : isAndroid ? "monospace" : "Menlo",
            _ => isWindows ? "Segoe UI Variable" : isAndroid ? "sans-serif" : "SF Pro Text"
        };

        _autoNightIsNight = session.AutoNightMode &&
            (DateTime.Now.Hour >= 20 || DateTime.Now.Hour < 7);
    }

    private static bool _autoNightIsNight;
    private static System.Timers.Timer? _autoNightTimer;

    /// <summary>Тема с учётом авто-ночного режима: ночью светлая тема
    /// подменяется ночной парой, днём ночная — светлой. «Системная» и
    /// изначально тёмная «Классическая» не трогаются.</summary>
    /// <param name="baseThemeOverride">Тема-основа вместо выбранной пользователем.</param>
    private static string EffectiveTheme(AppSession session, string? baseThemeOverride = null)
    {
        var theme = string.IsNullOrWhiteSpace(baseThemeOverride) ? session.Theme : baseThemeOverride;

        if (!session.AutoNightMode ||
            string.Equals(theme, ThemeCatalog.SystemTheme, StringComparison.OrdinalIgnoreCase))
        {
            return theme;
        }

        var isNight = DateTime.Now.Hour >= 20 || DateTime.Now.Hour < 7;
        return (theme, isNight) switch
        {
            ("Синяя", true) => "Ночная синяя",
            ("Зелёная", true) => "Ночная зелёная",
            ("Фиолетовая", true) => "Ночная фиолетовая",
            ("Ночная синяя", false) => "Синяя",
            ("Ночная зелёная", false) => "Зелёная",
            ("Ночная фиолетовая", false) => "Фиолетовая",
            _ => theme
        };
    }

    /// <summary>Раз в минуту проверяет смену дня/ночи и перекрашивает интерфейс.</summary>
    private static void EnsureAutoNightTimer()
    {
        if (_autoNightTimer is not null)
        {
            return;
        }

        _autoNightTimer = new System.Timers.Timer(60_000)
        {
            AutoReset = true
        };
        _autoNightTimer.Elapsed += (_, _) =>
            MainThread.BeginInvokeOnMainThread(CheckAutoNightTick);
        _autoNightTimer.Start();
    }

    private static void CheckAutoNightTick()
    {
        try
        {
            var session = AppServices.Get<AppSession>();
            if (!session.AutoNightMode)
            {
                return;
            }

            var isNight = DateTime.Now.Hour >= 20 || DateTime.Now.Hour < 7;
            if (isNight == _autoNightIsNight)
            {
                return;
            }

            _autoNightIsNight = isNight;
            ApplyAppearance();
            session.NotifyAppearanceChanged();
        }
        catch
        {
            // Тик авто-ночи не должен ронять приложение.
        }
    }

    /// <summary>Возвращает палитру выбранной темы; «Системная» берёт тему системы.</summary>
    private static ThemePalette ResolvePalette(string? theme)
    {
        if (string.Equals(theme, ThemeCatalog.SystemTheme, StringComparison.OrdinalIgnoreCase))
        {
            var isDark = ResolveDarkTheme(ThemeCatalog.SystemTheme);
            return isDark
                ? ThemeCatalog.Resolve(ThemeCatalog.DefaultTheme)
                : ThemeCatalog.Resolve("Синяя");
        }

        return ThemeCatalog.Resolve(theme);
    }

    /// <summary>Пересобирает стили пузырей под выбранную форму (как в Telegram).</summary>
    private static void ApplyBubbleShape(ResourceDictionary res, string shape)
    {
        var (me, them) = shape switch
        {
            "straight" or "Прямая" => ("0,0,0,0", "0,0,0,0"),
            "soft" or "Мягкая" => ("8,8,0,8", "8,8,8,0"),
            _ => ("16,16,0,16", "16,16,16,0")
        };

        var padding = res.TryGetValue("BubblePadding", out var value) && value is Thickness thickness
            ? thickness
            : new Thickness(12, 9);
        // На широком окне пузырь должен быть читаемой колонкой, а не полоской 320 px.
        var maxWidth = DeviceInfo.Platform == DevicePlatform.WinUI ? 560d : 320d;

        res["MessageBubbleMe"] = BuildBubbleStyle(
            (Color)res["MessageMe"],
            me,
            LayoutOptions.End,
            padding,
            maxWidth);

        res["MessageBubbleThem"] = BuildBubbleStyle(
            (Color)res["MessageThem"],
            them,
            LayoutOptions.Start,
            padding,
            maxWidth);
    }

    private static Style BuildBubbleStyle(
        Color background,
        string radius,
        LayoutOptions alignment,
        Thickness padding,
        double maxWidth)
    {
        var corners = radius
            .Split(',')
            .Select(item => double.TryParse(item, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0d)
            .ToArray();

        var round = corners.Length switch
        {
            1 => new CornerRadius(corners[0]),
            2 => new CornerRadius(corners[0], corners[1], corners[0], corners[1]),
            4 => new CornerRadius(corners[0], corners[1], corners[2], corners[3]),
            _ => new CornerRadius(16)
        };

        var style = new Style(typeof(Border));

        style.Setters.Add(new Setter { Property = Border.BackgroundColorProperty, Value = background });
        style.Setters.Add(new Setter { Property = Border.StrokeThicknessProperty, Value = 0d });
        style.Setters.Add(new Setter
        {
            Property = Border.StrokeShapeProperty,
            Value = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = round }
        });
        style.Setters.Add(new Setter { Property = Border.PaddingProperty, Value = padding });
        style.Setters.Add(new Setter { Property = Border.MaximumWidthRequestProperty, Value = maxWidth });
        style.Setters.Add(new Setter
        {
            Property = Border.MarginProperty,
            Value = new Thickness(0, 2, 0, 3)
        });
        style.Setters.Add(new Setter { Property = Layout.HorizontalOptionsProperty, Value = alignment });

        return style;
    }

    private static void ApplyDensity(ResourceDictionary res, string density)
    {
        (Thickness bubble, Thickness row) = density switch
        {
            "compact" or "Компактная" => (new Thickness(10, 6), new Thickness(12, 2)),
            "spacious" or "Просторная" => (new Thickness(16, 12), new Thickness(16, 5)),
            _ => (new Thickness(12, 9), new Thickness(14, 3))
        };

        res["BubblePadding"] = bubble;
        res["MessageRowPadding"] = row;
    }

    private static void ApplyAccent(ResourceDictionary res, string accent, ThemePalette palette)
    {
        var color = string.IsNullOrWhiteSpace(accent) || accent == UseThemeAccent
            ? palette.AccentColor
            : ParseColor(accent, palette.Accent);

        res["Accent"] = color;
        res["AccentHover"] = accent == UseThemeAccent || string.IsNullOrWhiteSpace(accent)
            ? palette.AccentHoverColor
            : Shift(color, 0.08);
        res["AccentText"] = TextOn(color);
        res["AccentSoft"] = color.WithAlpha(0x22 / 255f);
        res["SelectionOverlay"] = color.WithAlpha(0x33 / 255f);
        res["FocusRing"] = color.WithAlpha(0x66 / 255f);

        // Свой пузырь берёт цвет из палитры (как в превью темы), а не из акцента.
        var messageMe = palette.MessageMeColor;
        res["MessageMe"] = messageMe;
        res["MessageMeText"] = TextOn(messageMe);
    }

    /// <summary>Производные токены из итоговой палитры (включая кастомную тему).</summary>
    private static void ApplyDerivedTokens(ResourceDictionary res, ThemePalette palette)
    {
        try
        {
            var surface = (Color)res["Surface"];
            var accent = (Color)res["Accent"];
            var warning = (Color)res["Warning"];
            res["SurfaceElevated"] = palette.IsDark ? Shift(surface, 0.04) : surface;
            res["SurfacePressed"] = Shift(surface, palette.IsDark ? 0.10 : -0.06);
            res["Scrim"] = palette.IsDark ? Color.FromArgb("#99000000") : Color.FromArgb("#660F172A");
            res["WarningSoft"] = warning.WithAlpha(0x22 / 255f);
            res["FocusRing"] = accent.WithAlpha(0x66 / 255f);
            if (!res.ContainsKey("TextOnDanger"))
            {
                res["TextOnDanger"] = Colors.White;
            }
        }
        catch
        {
            // Производные токены не должны ломать применение темы.
        }
    }

    /// <summary>Выбирает белый или тёмный текст с максимальным контрастом на фоне.</summary>
    private static Color TextOn(Color background)
    {
        var white = Colors.White;
        var dark = Color.FromArgb("#10151C");
        return Contrast(background, white) >= Contrast(background, dark) ? white : dark;
    }

    private static double Contrast(Color first, Color second)
    {
        var a = RelativeLuminance(first);
        var b = RelativeLuminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double RelativeLuminance(Color color)
    {
        static double Channel(float value)
        {
            var v = value;
            return v <= 0.03928f ? v / 12.92f : Math.Pow((v + 0.055f) / 1.055f, 2.4);
        }
        return 0.2126 * Channel(color.Red) +
               0.7152 * Channel(color.Green) +
               0.0722 * Channel(color.Blue);
    }

    /// <summary>Значение акцента, означающее «использовать акцент темы».</summary>
    public const string UseThemeAccent = "Как в теме";

    /// <summary>Накладывает произвольные цвета (черновик конструктора) поверх
    /// палитры, акцента и активной своей темы. Используется для живого
    /// предпросмотра, пока пользователь подбирает цвета.</summary>
    private static void ApplyColorOverrides(
        ResourceDictionary res,
        IReadOnlyDictionary<string, string>? overrides)
    {
        if (overrides is null || overrides.Count == 0)
        {
            return;
        }

        var applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in overrides)
        {
            var key = ThemeColorRoles.NormalizeKey(pair.Key);
            if (key is null || !ThemeColor.TryParse(pair.Value, out var color))
            {
                continue;
            }

            res[key] = color;
            applied.Add(key);
        }

        if (applied.Contains("Accent"))
        {
            var accent = (Color)res["Accent"];
            res["AccentSoft"] = accent.WithAlpha(0x22 / 255f);
            res["SelectionOverlay"] = accent.WithAlpha(0x33 / 255f);
            res["AccentText"] = TextOn(accent);

            if (!applied.Contains("MessageMe"))
            {
                res["MessageMe"] = accent;
            }
        }

        if (applied.Contains("MessageMe"))
        {
            res["MessageMeText"] = TextOn((Color)res["MessageMe"]);
        }

        // Полупрозрачные варианты статусов следуют за своим цветом.
        if (applied.Contains("Success"))
        {
            res["SuccessSoft"] = ((Color)res["Success"]).WithAlpha(0x22 / 255f);
        }

        if (applied.Contains("Danger"))
        {
            res["DangerSoft"] = ((Color)res["Danger"]).WithAlpha(0x22 / 255f);
        }

        // Цвета наведения — чуть светлее/темнее своей базы.
        if (applied.Contains("Surface"))
        {
            res["SurfaceHover"] = Shift((Color)res["Surface"], 0.10);
        }

        if (applied.Contains("BorderColor"))
        {
            res["BorderHover"] = Shift((Color)res["BorderColor"], 0.14);
        }
    }

    /// <summary>Сдвигает цвет к светлому или тёмному — для цвета наведения.</summary>
    private static Color Shift(Color color, double amount)
    {
        var luminance = (color.Red * 0.299) + (color.Green * 0.587) + (color.Blue * 0.114);
        var toWhite = luminance < 0.5;

        static float Mix(float channel, float target, double amount) =>
            (float)(channel + ((target - channel) * amount));

        var red = Mix(color.Red, toWhite ? 1f : 0f, amount);
        var green = Mix(color.Green, toWhite ? 1f : 0f, amount);
        var blue = Mix(color.Blue, toWhite ? 1f : 0f, amount);

        return Color.FromRgb(red, green, blue);
    }

    /// <summary>Накладывает цвета активной своей темы поверх палитры и акцента.
    /// Неизвестные ключи игнорируются — так темы из старых версий не ломают
    /// оформление.</summary>
    private static void ApplyCustomTheme(ResourceDictionary res, AppSession session)
    {
        // В конструкторе темы показываем «чистую» тему, а сохранённую свою —
        // только по явному выбору пользователя.
        if (SuppressCustomTheme)
        {
            return;
        }

        var theme = session.ActiveCustomTheme;
        if (theme is null)
        {
            return;
        }

        ApplyColorOverrides(res, theme.Colors);
    }

    /// <summary>Не применять сохранённую свою тему (используется конструктором
    /// оформления для предпросмотра).</summary>
    public static bool SuppressCustomTheme { get; set; }

    private static void ApplyFontScale(ResourceDictionary res, string scale)
    {
        (double body, double caption, double message, double title, double h2, double heading) = scale switch
        {
            "small" or "Маленький" => (13, 11, 14, 15, 16, 19),
            "large" or "Крупный" => (16, 13, 17, 18, 20, 25),
            _ => (14, 12, 15, 16, 18, 22)
        };

        res["FontSizeBody"] = body;
        res["FontSizeCaption"] = caption;
        res["FontSizeMessage"] = message;
        res["FontSizeTitle"] = title;
        res["FontSizeH2"] = h2;
        res["FontSizeHeading"] = heading;
    }

    private static bool ResolveDarkTheme(string theme)
    {
        if (string.Equals(theme, "Системная", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return AppInfo.Current.RequestedTheme == AppTheme.Dark;
            }
            catch
            {
                return true;
            }
        }

        return !string.Equals(theme, "Светлая", StringComparison.OrdinalIgnoreCase);
    }

    private static Color ParseColor(string value, string fallback)
    {
        try
        {
            return Color.FromArgb(value);
        }
        catch
        {
            return Color.FromArgb(fallback);
        }
    }

    /// <summary>Читает сохранённое оформление и применяет его при старте.</summary>
    public static async Task LoadAppearanceAsync()
    {
        try
        {
            var secrets = AppServices.Get<SecretStore>();
            var session = AppServices.Get<AppSession>();

            var values = await secrets.GetManyAsync(new[]
            {
                ThemeKey,
                AccentKey,
                FontKey,
                DensityKey,
                NameColorKey,
                MessageFontKey,
                AutoNightKey,
                AvatarShapeKey,
                NotificationsEnabledKey,
                WallpaperKey,
                WallpaperDimKey,
                CustomThemesKey,
                ActiveCustomThemeKey,
                TcpHostKey,
                TcpPortKey,
                TransportKey,
                ProxyKey
            });

            string? Get(string key) =>
                values.TryGetValue(key, out var value) ? value : null;

            var theme = Get(ThemeKey);
            var accent = Get(AccentKey);
            var font = Get(FontKey);
            var density = Get(DensityKey);
            var nameColor = Get(NameColorKey);
            var messageFont = Get(MessageFontKey);
            var autoNight = Get(AutoNightKey);
            var avatarShape = Get(AvatarShapeKey);
            var notificationsEnabled = Get(NotificationsEnabledKey);
            var wallpaper = Get(WallpaperKey);
            var wallpaperDim = Get(WallpaperDimKey);
            var customThemes = Get(CustomThemesKey);
            var activeCustomTheme = Get(ActiveCustomThemeKey);
            var tcpHost = Get(TcpHostKey);
            var tcpPort = Get(TcpPortKey);
            var transport = Get(TransportKey);
            var proxy = Get(ProxyKey);

            session.TcpHost = tcpHost ?? string.Empty;
            if (int.TryParse(tcpPort, out var parsedPort) && parsedPort > 0)
            {
                session.TcpPort = parsedPort;
            }

            if (!string.IsNullOrWhiteSpace(transport))
            {
                session.TransportMode = transport;
            }

            session.ProxyUrl = proxy ?? string.Empty;
            AppServices.Get<ApiClient>().SetProxy(session.ProxyUrl);

            if (!string.IsNullOrWhiteSpace(theme))
            {
                session.Theme = theme;
            }

            if (!string.IsNullOrWhiteSpace(accent))
            {
                session.Accent = accent;
            }

            if (!string.IsNullOrWhiteSpace(font))
            {
                session.FontScale = font;
            }

            if (!string.IsNullOrWhiteSpace(density))
            {
                session.Density = density;
            }

            if (!string.IsNullOrWhiteSpace(nameColor))
            {
                session.NameColor = nameColor;
            }

            if (!string.IsNullOrWhiteSpace(messageFont))
            {
                session.MessageFont = messageFont;
            }

            if (!string.IsNullOrWhiteSpace(autoNight))
            {
                session.AutoNightMode = autoNight == "1";
            }

            if (!string.IsNullOrWhiteSpace(avatarShape))
            {
                session.AvatarShape = avatarShape;
            }

            if (!string.IsNullOrWhiteSpace(notificationsEnabled))
            {
                session.NotificationsEnabled = notificationsEnabled == "1";
            }

            session.WallpaperPath = wallpaper ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(wallpaperDim))
            {
                session.WallpaperDim = wallpaperDim == "1";
            }

            if (!string.IsNullOrWhiteSpace(customThemes))
            {
                try
                {
                    session.CustomThemes = ChatJson.Deserialize<List<CustomTheme>>(customThemes)
                        ?? new List<CustomTheme>();
                }
                catch
                {
                    session.CustomThemes = new List<CustomTheme>();
                }
            }

            if (!string.IsNullOrWhiteSpace(activeCustomTheme))
            {
                session.ActiveCustomThemeId = activeCustomTheme;
            }

            ApplyAppearance();
        }
        catch
        {
            ApplyAppearance();
        }
    }

    /// <summary>Сохраняет оформление в зашифрованное хранилище устройства.</summary>
    public static async Task SaveAppearanceAsync()
    {
        try
        {
            var secrets = AppServices.Get<SecretStore>();
            var session = AppServices.Get<AppSession>();

            var payload = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ThemeKey] = session.Theme,
                [AccentKey] = session.Accent,
                [FontKey] = session.FontScale,
                [DensityKey] = session.Density,
                [NameColorKey] = session.NameColor,
                [MessageFontKey] = session.MessageFont,
                [AutoNightKey] = session.AutoNightMode ? "1" : "0",
                [AvatarShapeKey] = session.AvatarShape,
                [NotificationsEnabledKey] = session.NotificationsEnabled ? "1" : "0",
                [WallpaperKey] = session.WallpaperPath,
                [WallpaperDimKey] = session.WallpaperDim ? "1" : "0",
                [CustomThemesKey] = ChatJson.Serialize(session.CustomThemes),
                [ActiveCustomThemeKey] = session.ActiveCustomThemeId,
                [TcpHostKey] = session.TcpHost,
                [TcpPortKey] = session.TcpPort.ToString(),
                [TransportKey] = session.TransportMode,
                [ProxyKey] = session.ProxyUrl
            };
            await secrets.SetManyAsync(payload);
        }
        catch
        {
            // Не удалось сохранить оформление — текущий сеанс всё равно применяет его.
        }
    }

#if WINDOWS
    private static void RegisterUriScheme()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\securechat");
            if (key is null) return;
            key.SetValue(string.Empty, "URL:SecureChat Protocol");
            key.SetValue("URL Protocol", string.Empty);
            using var command = key.CreateSubKey(@"shell\open\command");
            command?.SetValue(string.Empty, $"\"{Environment.ProcessPath}\" \"%1\"");
        }
        catch
        {
            // Регистрация протокола не критична для работы приложения.
        }
    }
#endif

    protected override Window CreateWindow(IActivationState? activationState)
    {
        AppServices.Get<NotificationService>().Initialize();

#if WINDOWS
        RegisterUriScheme();
        try
        {
            foreach (var arg in Environment.GetCommandLineArgs().Skip(1))
            {
                if (arg.StartsWith("securechat:", StringComparison.OrdinalIgnoreCase) ||
                    arg.Contains("/invite/", StringComparison.OrdinalIgnoreCase) ||
                    arg.Contains("/u/", StringComparison.OrdinalIgnoreCase))
                {
                    HandleIncomingLink(arg);
                }
            }
        }
        catch
        {
            // Некорректные аргументы запуска игнорируем.
        }
#endif

        var window = new Window(new NavigationPage(AppServices.Get<LoginPage>()))
        {
            Title = "SecureChat",
            FlowDirection = LocalizationService.CurrentFlow
        };
        _trayWindow = window;

        // Android дополнительно сообщает о foreground/background из MainActivity.
        window.Activated += (_, _) => AppLifecycle.IsForeground = true;
        window.Deactivated += (_, _) => AppLifecycle.IsForeground = false;
        window.Resumed += (_, _) => AppLifecycle.IsForeground = true;
        window.Stopped += (_, _) => AppLifecycle.IsForeground = false;

        if (DeviceInfo.Platform == DevicePlatform.WinUI)
        {
            window.Width = 1180;
            window.Height = 800;
            window.MinimumWidth = 900;
            window.MinimumHeight = 600;

#if WINDOWS
            window.Created += (_, _) =>
            {
                WindowPlacement.Attach(window);
                TrayService.Attach(
                    window,
                    ShowMainWindowFromTray,
                    () =>
                    {
                        TrayService.Finish();
                        Application.Current?.Quit();
                    });
            };
#endif
        }

        return window;
    }

#if WINDOWS
    private static void ShowMainWindowFromTray()
    {
        if (_trayWindow?.Handler?.PlatformView is not Microsoft.Maui.MauiWinUIWindow native)
            return;
        try
        {
            native.AppWindow.Show();
            if (native.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
                presenter.Restore();
            native.Activate();
        }
        catch { }
    }
#endif

    /// <summary>Главный экран после входа: двухпанельный на Windows, Shell на Android.</summary>
    public static Page CreateMainPage()
    {
        if (DeviceInfo.Platform == DevicePlatform.WinUI)
        {
            var desktop = new DesktopMainPage();
            NavigationPage.SetHasNavigationBar(desktop, false);
            return new NavigationPage(desktop);
        }

        return new AppShell();
    }

    public static void SetRoot(Page page)
    {
        var app = Current;
        if (app is null || app.Windows.Count == 0)
        {
            return;
        }

        var window = app.Windows[0];
        DisposeRootPages(window.Page);

        window.Page = page;
        window.Title = "SecureChat";
    }

    private static void DisposeRootPages(Page? page)
    {
        if (page is NavigationPage navigation)
        {
            foreach (var item in navigation.Navigation.NavigationStack.ToArray())
            {
                if (item is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }

            return;
        }

        if (page is IDisposable disposablePage)
        {
            disposablePage.Dispose();
        }
    }
}
