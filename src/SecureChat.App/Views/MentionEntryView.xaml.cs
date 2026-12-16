using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Graphics;
using SecureChat.App.Services;

namespace SecureChat.App.Views;

/// <summary>
/// Поле ввода сообщения с меню @упоминаний в стиле Telegram:
/// меню появляется сразу на «@» (полный список участников), фильтруется по
/// префиксу логина при печати, первая строка выделена, стрелки/Enter/Esc
/// работают (Windows), выбор вставляет «@username » и оставляет каретку.
/// Используется в чатах пространств и в окне комментариев к постам каналов.
/// </summary>
public partial class MentionEntryView : ContentView
{
    private const int RowHeight = 46;

    /// <summary>Элемент меню: логин участника + первая буква на аватарке.</summary>
    public sealed class MentionItem
    {
        public required string Username { get; init; }

        public string Initial => string.Equals(Username, "all", StringComparison.OrdinalIgnoreCase)
            ? "👥"
            : Username.Length == 0 ? "?" : Username[..1].ToUpperInvariant();

        public string Subtitle => string.Equals(Username, "all", StringComparison.OrdinalIgnoreCase)
            ? Loc.T("rs_182", "упомянуть всех участников")
            : "@" + Username;
    }

    private readonly List<string> _usernames = new();
    private readonly List<string> _rowUsernames = new();
    private string? _programmaticText;
    private int _tokenStart;
    private int _highlightIndex;
    private string _token = string.Empty;

    public MentionEntryView()
    {
        InitializeComponent();
        InnerEntry.TextChanged += (_, e) => TextChanged?.Invoke(this, e);
    }

    /// <summary>Отправка по Enter / кнопке Send.</summary>
    public event EventHandler? Completed;

    /// <summary>Проброшенное событие изменения текста (черновики и «печатает»).</summary>
    public event EventHandler<TextChangedEventArgs>? TextChanged;

    /// <summary>Внутренний Entry: для платформенных хуков (Ctrl+V) и фокуса.</summary>
    public Microsoft.Maui.Controls.InputView Editable => InnerEntry;

    /// <summary>Логины участников пространства для меню упоминаний.</summary>
    public void SetMembers(IEnumerable<string> usernames)
    {
        _usernames.Clear();
        _usernames.AddRange(usernames ?? []);
        _usernames.Sort(StringComparer.OrdinalIgnoreCase);
        HideMenu();
    }

    /// <summary>Показывать в меню строку «@all» (владелец и администраторы).</summary>
    public void SetShowAll(bool showAll) => _showAll = showAll;

    private bool _showAll;

    /// <summary>Скрывает меню упоминаний.</summary>
    public void HideMenu()
    {
        MentionMenu.IsVisible = false;
        _rowUsernames.Clear();
        _highlightIndex = 0;
        _tokenStart = -1;
        _token = string.Empty;
    }

    /// <summary>Передаёт фокус полю ввода.</summary>
    public void FocusInput()
    {
        InnerEntry.Focus();
    }

    #region Фасад над Entry

    public string Text
    {
        get => InnerEntry.Text;
        set
        {
            // Запоминаем программное значение: событие TextChanged может прийти,
            // а может и не прийти — в обоих случаях меню не должно сбоить.
            _programmaticText = value ?? string.Empty;
            InnerEntry.Text = _programmaticText;
            HideMenu();
        }
    }

    public int CursorPosition
    {
        get => InnerEntry.CursorPosition;
        set => InnerEntry.CursorPosition = value;
    }

    public static readonly BindableProperty PlaceholderProperty =
        BindableProperty.Create(nameof(Placeholder), typeof(string),
            typeof(MentionEntryView), string.Empty,
            propertyChanged: (bindable, oldValue, newValue) =>
            {
                if (bindable is MentionEntryView view)
                {
                    view.InnerEntry.Placeholder = (string)newValue;
                }
            });

    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    public bool IsReadOnly
    {
        get => InnerEntry.IsReadOnly;
        set => InnerEntry.IsReadOnly = value;
    }

    #endregion

    #region Меню, телеграм-стиль

    /// <summary>Ближайший токен @логин перед каретой (или null): позиция @ и напечатанный кусок.
    /// Пустой кусок после «@» — тоже валидный токен: меню показывает всех участников.</summary>
    private (int Start, string Token)? FindToken(string text, int caret)
    {
        var start = -1;
        for (var i = caret - 1; i >= 0; i--)
        {
            var c = text[i];
            if (c == '@')
            {
                start = i;
                break;
            }

            if (char.IsWhiteSpace(c) || !(char.IsLetterOrDigit(c) || c == '_'))
            {
                break;
            }
        }

        if (start < 0)
        {
            return null;
        }

        // @ должен стоять в начале текста или после разделителя.
        if (start > 0)
        {
            var before = text[start - 1];
            if (char.IsLetterOrDigit(before) || before == '_' || before == '@')
            {
                return null;
            }
        }

        return (start, text[(start + 1)..caret]);
    }

    private void OnInnerTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_programmaticText is not null)
        {
            // Все ещё программное значение (или его эхо) — меню не трогаем.
            if (string.Equals(e.NewTextValue, _programmaticText, StringComparison.Ordinal))
            {
                return;
            }

            // Дальше текст уже менялся пользователем — меняем меню.
            _programmaticText = null;
        }

        UpdateMenu();
    }

    private void UpdateMenu()
    {
        var text = InnerEntry.Text ?? string.Empty;
        var caret = Math.Clamp(InnerEntry.CursorPosition, 0, text.Length);
        var token = FindToken(text, caret);

        if (token is null || _usernames.Count == 0)
        {
            HideMenu();
            return;
        }

        var (start, typed) = token.Value;
        var exact = typed.Length > 0 ? typed : null;
        var matches = _usernames
            .Where(name => typed.Length == 0 || name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            .OrderBy(name =>
            {
                if (exact is not null && string.Equals(name, exact, StringComparison.OrdinalIgnoreCase))
                {
                    return -1; // точное совпадение первым
                }

                return 0;
            })
            .ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _tokenStart = start;
        _token = typed;

        // Строка «@all» — первой, если модератору разрешено и префикс подходит.
        if (_showAll && "all".StartsWith(typed, StringComparison.OrdinalIgnoreCase))
        {
            matches.RemoveAll(name => string.Equals(name, "all", StringComparison.OrdinalIgnoreCase));
            matches.Insert(0, "all");
        }

        if (matches.Count == 0)
        {
            HideMenu();
            return;
        }

        _rowUsernames.Clear();
        _rowUsernames.AddRange(matches);
        _highlightIndex = 0;
        RebuildRows();

        MentionMenu.HeightRequest = Math.Min(286, _rowUsernames.Count * RowHeight + 10);
        MentionMenu.IsVisible = true;
    }

    private void HighlightRelative(int delta)
    {
        if (_rowUsernames.Count == 0)
        {
            return;
        }

        var next = Math.Clamp(_highlightIndex + delta, 0, _rowUsernames.Count - 1);
        if (next != _highlightIndex)
        {
            _highlightIndex = next;
            RebuildRows();
        }
    }

    private void PickHighlighted()
    {
        if (_highlightIndex >= 0 && _highlightIndex < _rowUsernames.Count)
        {
            Pick(_rowUsernames[_highlightIndex]);
        }
    }

    private void RebuildRows()
    {
        MentionList.Children.Clear();
        for (var index = 0; index < _rowUsernames.Count; index++)
        {
            var item = new MentionItem { Username = _rowUsernames[index] };
            MentionList.Children.Add(CreateItem(item, index == _highlightIndex));
        }
    }

    private View CreateItem(MentionItem item, bool isHighlighted)
    {
        // Паттерн как в эмодзи-пикере: Command с захватом логина — надёжно
        // срабатывает и на Windows, и на Android.
        var chosen = item.Username;

        var row = new Border
        {
            Padding = new Thickness(8, 6),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(10) },
            MinimumHeightRequest = RowHeight,
            // Не Transparent: на Windows прозрачный фон не участвует в hit-test,
            // и тап по строке не срабатывает (в Telegram подсветка строк видна так же).
            BackgroundColor = isHighlighted
                ? Color.FromArgb("#33007ACC") // заметная акцентная полоса выделения
                : ResolveResource<Color>("Surface", Color.FromArgb("#1E2430")),
            GestureRecognizers =
            {
                new TapGestureRecognizer
                {
                    Command = new Command(() => Pick(chosen))
                }
            }
        };

        row.Content = new HorizontalStackLayout
        {
            Spacing = 10,
            Children =
            {
                new Border
                {
                    WidthRequest = 34,
                    HeightRequest = 34,
                    BackgroundColor = ResolveResource<Color>("Accent", Color.FromArgb("#0088CC")),
                    StrokeShape = new Ellipse(),
                    StrokeThickness = 0,
                    VerticalOptions = LayoutOptions.Center,
                    Content = new Label
                    {
                        Text = item.Initial,
                        FontSize = 14,
                        FontAttributes = FontAttributes.Bold,
                        TextColor = ResolveResource<Color>("AccentText", Colors.White),
                        HorizontalOptions = LayoutOptions.Center,
                        VerticalOptions = LayoutOptions.Center
                    }
                },
                new VerticalStackLayout
                {
                    Spacing = 1,
                    VerticalOptions = LayoutOptions.Center,
                    Children =
                    {
                        new Label
                        {
                            Text = item.Username,
                            FontSize = 15,
                            FontAttributes = FontAttributes.Bold,
                            TextColor = ResolveResource<Color>("TextPrimary", Colors.Black),
                            VerticalOptions = LayoutOptions.Center
                        },
                        new Label
                        {
                            Text = item.Subtitle,
                            FontSize = 12,
                            TextColor = ResolveResource<Color>("TextMuted", Colors.Gray),
                            VerticalOptions = LayoutOptions.Center
                        }
                    }
                }
            }
        };

        return row;
    }

    /// <summary>Вставляет «@username » вместо напечатанного токена, каретка после пробела.</summary>
    private void Pick(string username)
    {
        var text = InnerEntry.Text ?? string.Empty;
        var caret = Math.Clamp(InnerEntry.CursorPosition, 0, text.Length);

        // Токен мог уже не совпадать с сохранённым — не ломаем чужой текст.
        if (_tokenStart < 0 || _tokenStart >= text.Length)
        {
            HideMenu();
            return;
        }

        var insertion = "@" + username + " ";
        var rebuilt = text[.._tokenStart] + insertion + text[Math.Min(caret, text.Length)..];

        Text = rebuilt;

        try
        {
            InnerEntry.CursorPosition = Math.Min(_tokenStart + insertion.Length, rebuilt.Length);
        }
        catch
        {
            // Каретка устанавливается не везде — не мешаем.
        }

        HideMenu();
    }

    private void OnInnerCompleted(object? sender, EventArgs e)
    {
        HideMenu();
        Completed?.Invoke(this, e);
    }

    #endregion

    #region Клавиатура (Windows: ↑ / ↓ / Enter / Esc)

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        if (Handler?.PlatformView is not null)
        {
            AttachPlatformHooks();
        }
        else
        {
            DetachPlatformHooks();
        }
    }

    partial void AttachPlatformHooks();

    partial void DetachPlatformHooks();

    /// <summary>Внутренняя: пересоздаёт строку меню (для наглядного выделения стрелками).
    /// Вызывается с платформенных хуков.</summary>
    private void OnMenuNavigationCommand(int direction) => HighlightRelative(direction);

    /// <summary>Внутренняя: принимает выделенную строку (Enter). Вызывается с хуков.</summary>
    private void OnMenuAcceptCommand() => PickHighlighted();

    /// <summary>Внутренняя: закрыть меню без выбора (Esc). Вызывается с хуков.</summary>
    private void OnMenuDismissCommand() => HideMenu();

    #endregion

    private static T ResolveResource<T>(string key, T fallback) where T : class
    {
        if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is T typed)
        {
            return typed;
        }

        return fallback;
    }
}
