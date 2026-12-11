using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>
/// C#-эквивалент HTML/CSS/JS-макета «Telegram Web»: список чатов, лента,
/// отправка сообщения и адаптивная раскладка для телефона.
/// Демо-страница: данные локальные, сервер и шифрование не используются.
/// </summary>
public sealed class TelegramWebDemoPage : ContentPage
{
    private sealed class DemoMessage
    {
        public required string Text { get; init; }
        public required string Time { get; init; }
        public required bool Out { get; init; }
    }

    private sealed class DemoChat
    {
        public required int Id { get; init; }
        public required string Name { get; init; }
        public required string Initials { get; init; }
        public required Color AvatarColor { get; init; }
        public required string Status { get; init; }
        public required string LastMessage { get; set; }
        public required string Time { get; set; }
        public required int Unread { get; set; }
        public required ObservableCollection<DemoMessage> Messages { get; init; }
    }

    private readonly ObservableCollection<DemoChat> _chats = new();
    private readonly ObservableCollection<DemoMessage> _visibleMessages = new();
    private readonly bool _isMobile = DeviceInfo.Platform == DevicePlatform.Android ||
                                      DeviceInfo.Platform == DevicePlatform.iOS;
    private readonly Grid _root = new();
    private readonly VerticalStackLayout _sidebar = new() { Spacing = 0 };
    private readonly Grid _chatPanel = new();
    private readonly CollectionView _chatList = new();
    private readonly CollectionView _messagesList = new();
    private readonly Entry _input = new();
    private readonly Label _demoAvatarText = new()
    {
        TextColor = Colors.White,
        FontSize = 16,
        HorizontalTextAlignment = TextAlignment.Center,
        VerticalTextAlignment = TextAlignment.Center
    };
    private readonly Label _demoName = new()
    {
        FontSize = 15,
        FontAttributes = FontAttributes.Bold,
        TextColor = Colors.Black
    };
    private readonly Label _demoStatus = new()
    {
        FontSize = 13,
        TextColor = Gray
    };
    private DemoChat? _current;
    private bool _showChat;

    private static readonly Color Blue = Color.FromArgb("#3390ec");
    private static readonly Color Gray = Color.FromArgb("#707579");
    private static readonly Color Light = Color.FromArgb("#f4f4f5");
    private static readonly Color Line = Color.FromArgb("#e7e7e7");
    private static readonly Color ChatBg = Color.FromArgb("#e6ebee");
    private static readonly Color OutBg = Color.FromArgb("#effdde");

    public TelegramWebDemoPage()
    {
        Title = "Telegram Web (демо)";
        NavigationPage.SetHasNavigationBar(this, false);
        BackgroundColor = Light;

        SeedChats();
        _chatList.ItemsSource = _chats;
        _messagesList.ItemsSource = _visibleMessages;
        _messagesList.SelectionMode = SelectionMode.None;

        BuildSidebar();
        BuildChatPanel();

        _root.ColumnDefinitions = _isMobile
            ? new ColumnDefinitionCollection { new() }
            : new ColumnDefinitionCollection { new(380), new() };
        _root.RowDefinitions = new RowDefinitionCollection { new() };
        _root.Children.Add(_sidebar);
        Grid.SetColumn(_sidebar, 0);
        _root.Children.Add(_chatPanel);
        Grid.SetColumn(_chatPanel, _isMobile ? 0 : 1);

        _showChat = !_isMobile;
        _chatPanel.IsVisible = _showChat;
        _sidebar.IsVisible = !_isMobile;

        Content = new Border
        {
            BackgroundColor = Colors.White,
            StrokeThickness = 0,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Fill,
            MaximumWidthRequest = 1600,
            Content = _root
        };

        SelectChat(_chats[0]);
    }

    private void SeedChats()
    {
        _chats.Add(new DemoChat
        {
            Id = 1,
            Name = "Алексей Петров",
            Initials = "АП",
            AvatarColor = Color.FromArgb("#ff8c00"),
            Status = "в сети",
            LastMessage = "Отлично, договорились!",
            Time = "14:32",
            Unread = 2,
            Messages = new ObservableCollection<DemoMessage>
            {
                M("Привет! Как дела?", "14:20", false),
                M("Привет! Всё хорошо, спасибо!", "14:22", true),
                M("Встретимся завтра в 15:00?", "14:25", false),
                M("Да, конечно. Где?", "14:28", true),
                M("В кафе на углу Пушкинской", "14:30", false),
                M("Отлично, договорились!", "14:32", false)
            }
        });
        _chats.Add(new DemoChat
        {
            Id = 2,
            Name = "Рабочий чат",
            Initials = "РЧ",
            AvatarColor = Color.FromArgb("#4caf50"),
            Status = "5 участников, 2 в сети",
            LastMessage = "Мария: Отправила файлы",
            Time = "13:45",
            Unread = 5,
            Messages = new ObservableCollection<DemoMessage>
            {
                M("Всем привет! Завтра созвон в 10:00", "12:00", false),
                M("Принял", "12:15", true),
                M("Отправила файлы по проекту", "13:45", false)
            }
        });
        _chats.Add(new DemoChat
        {
            Id = 3,
            Name = "Мария Иванова",
            Initials = "МИ",
            AvatarColor = Color.FromArgb("#e91e63"),
            Status = "была в 12:30",
            LastMessage = "Спасибо за помощь!",
            Time = "12:30",
            Unread = 0,
            Messages = new ObservableCollection<DemoMessage>
            {
                M("Можешь помочь с задачей?", "11:00", false),
                M("Конечно, что нужно?", "11:15", true),
                M("Нужно проверить код", "11:20", false),
                M("Спасибо за помощь!", "12:30", false)
            }
        });
        _chats.Add(new DemoChat
        {
            Id = 4,
            Name = "Telegram",
            Initials = "T",
            AvatarColor = Color.FromArgb("#0088cc"),
            Status = "сервисные уведомления",
            LastMessage = "Код подтверждения: 12345",
            Time = "11:20",
            Unread = 1,
            Messages = new ObservableCollection<DemoMessage> { M("Код подтверждения: 12345", "11:20", false) }
        });
        _chats.Add(new DemoChat
        {
            Id = 5,
            Name = "Дмитрий Сидоров",
            Initials = "ДС",
            AvatarColor = Color.FromArgb("#9c27b0"),
            Status = "был вчера",
            LastMessage = "До встречи!",
            Time = "Вчера",
            Unread = 0,
            Messages = new ObservableCollection<DemoMessage>
            {
                M("Привет!", "18:00", false),
                M("Привет!", "18:05", true),
                M("До встречи!", "18:10", false)
            }
        });
        _chats.Add(new DemoChat
        {
            Id = 6,
            Name = "Новости IT",
            Initials = "NI",
            AvatarColor = Color.FromArgb("#ff5722"),
            Status = "канал, 15 432 подписчика",
            LastMessage = "Вышел новый релиз...",
            Time = "Вчера",
            Unread = 12,
            Messages = new ObservableCollection<DemoMessage> { M("Вышел новый релиз фреймворка!", "15:00", false) }
        });
        _chats.Add(new DemoChat
        {
            Id = 7,
            Name = "Елена Козлова",
            Initials = "ЕК",
            AvatarColor = Color.FromArgb("#3f51b5"),
            Status = "была 2 дня назад",
            LastMessage = "Фото из отпуска",
            Time = "Пн",
            Unread = 0,
            Messages = new ObservableCollection<DemoMessage> { M("Смотри какие фото из отпуска!", "10:00", false) }
        });
        _chats.Add(new DemoChat
        {
            Id = 8,
            Name = "Семья",
            Initials = "С",
            AvatarColor = Color.FromArgb("#00bcd4"),
            Status = "4 участника",
            LastMessage = "Мама: Приезжайте на выходные",
            Time = "Пн",
            Unread = 3,
            Messages = new ObservableCollection<DemoMessage> { M("Приезжайте на выходные!", "09:00", false) }
        });
    }

    private static DemoMessage M(string text, string time, bool outMsg) =>
        new() { Text = text, Time = time, Out = outMsg };

    private static void AddAt(Grid grid, View view, int column, int row)
    {
        grid.Children.Add(view);
        Grid.SetColumn(view, column);
        Grid.SetRow(view, row);
    }

    private void BuildSidebar()
    {
        var menu = new Button
        {
            Text = "☰",
            FontSize = 20,
            WidthRequest = 40,
            HeightRequest = 40,
            Padding = 0,
            BackgroundColor = Colors.Transparent,
            TextColor = Gray,
            VerticalOptions = LayoutOptions.Center
        };
        menu.Clicked += (_, _) => _ = Navigation.PopAsync();

        var search = new SearchBar
        {
            Placeholder = "Поиск",
            BackgroundColor = Light,
            TextColor = Colors.Black,
            FontSize = 14,
            VerticalOptions = LayoutOptions.Center
        };
        search.TextChanged += (_, e) =>
        {
            var query = e.NewTextValue?.Trim() ?? string.Empty;
            _chatList.ItemsSource = string.IsNullOrWhiteSpace(query)
                ? _chats
                : new ObservableCollection<DemoChat>(_chats.Where(c =>
                    c.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    c.LastMessage.Contains(query, StringComparison.OrdinalIgnoreCase)));
        };

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection { new(GridLength.Auto), new() },
            ColumnSpacing = 12,
            Padding = new Thickness(16, 12),
            BackgroundColor = Colors.White
        };
        header.Children.Add(menu);
        header.Children.Add(search);
        Grid.SetColumn(search, 1);

        _chatList.ItemTemplate = new DataTemplate(() =>
        {
            var avatar = new Border
            {
                WidthRequest = 54,
                HeightRequest = 54,
                StrokeThickness = 0,
                VerticalOptions = LayoutOptions.Center
            };
            avatar.StrokeShape = new Ellipse();
            avatar.SetBinding(BackgroundColorProperty, nameof(DemoChat.AvatarColor));
            var initial = new Label
            {
                FontSize = 20,
                TextColor = Colors.White,
                HorizontalTextAlignment = TextAlignment.Center,
                VerticalTextAlignment = TextAlignment.Center
            };
            initial.SetBinding(Label.TextProperty, nameof(DemoChat.Initials));
            avatar.Content = initial;

            var name = new Label { FontSize = 15, TextColor = Colors.Black, LineBreakMode = LineBreakMode.TailTruncation };
            name.SetBinding(Label.TextProperty, nameof(DemoChat.Name));
            var time = new Label { FontSize = 12, TextColor = Gray, VerticalOptions = LayoutOptions.Center };
            time.SetBinding(Label.TextProperty, nameof(DemoChat.Time));
            var preview = new Label { FontSize = 14, TextColor = Gray, LineBreakMode = LineBreakMode.TailTruncation };
            preview.SetBinding(Label.TextProperty, nameof(DemoChat.LastMessage));

            var head = new Grid { ColumnDefinitions = new ColumnDefinitionCollection { new(), new(GridLength.Auto) } };
            head.Children.Add(name);
            head.Children.Add(time);
            Grid.SetColumn(time, 1);

            var badge = new Border
            {
                StrokeThickness = 0,
                BackgroundColor = Blue,
                Padding = new Thickness(8, 2),
                HorizontalOptions = LayoutOptions.End,
                VerticalOptions = LayoutOptions.End
            };
            badge.StrokeShape = new RoundRectangle { CornerRadius = 12 };
            var badgeText = new Label { FontSize = 12, TextColor = Colors.White };
            badgeText.SetBinding(Label.TextProperty, nameof(DemoChat.Unread));
            badge.Content = badgeText;
            badge.SetBinding(IsVisibleProperty, new Binding(nameof(DemoChat.Unread), converter: new PositiveToBoolConverter()));

            var content = new Grid { ColumnDefinitions = new ColumnDefinitionCollection { new(), new(GridLength.Auto) }, RowDefinitions = new RowDefinitionCollection { new(), new() }, ColumnSpacing = 12 };
            AddAt(content, head, 0, 0);
            AddAt(content, preview, 0, 1);
            AddAt(content, badge, 1, 1);

            var cell = new Grid { ColumnDefinitions = new ColumnDefinitionCollection { new(GridLength.Auto), new() }, Padding = new Thickness(16, 10), ColumnSpacing = 12 };
            AddAt(cell, avatar, 0, 0);
            AddAt(cell, content, 1, 0);

            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => SelectChat((DemoChat)((BindableObject)cell).BindingContext);
            cell.GestureRecognizers.Add(tap);
            return cell;
        });

        _chatList.BackgroundColor = Colors.White;
        _chatList.VerticalScrollBarVisibility = ScrollBarVisibility.Never;

        _sidebar.Children.Add(header);
        _sidebar.Children.Add(_chatList);
    }

    private void BuildChatPanel()
    {
        _chatPanel.BackgroundColor = ChatBg;
        _chatPanel.RowDefinitions = new RowDefinitionCollection
        {
            new(GridLength.Auto), new(), new(GridLength.Auto)
        };

        var back = new Button
        {
            Text = "←",
            FontSize = 22,
            WidthRequest = 40,
            Padding = 0,
            BackgroundColor = Colors.Transparent,
            TextColor = Gray,
            IsVisible = _isMobile
        };
        back.Clicked += (_, _) => ShowList();

        var avatar = new Border
        {
            WidthRequest = 42,
            HeightRequest = 42,
            StrokeThickness = 0,
            BackgroundColor = Blue,
            VerticalOptions = LayoutOptions.Center
        };
        avatar.StrokeShape = new Ellipse();
        avatar.Content = _demoAvatarText;

        var info = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        info.Children.Add(_demoName);
        info.Children.Add(_demoStatus);

        var icon = new Button { Text = "🔍", FontSize = 18, BackgroundColor = Colors.Transparent, TextColor = Gray, WidthRequest = 40, Padding = 0 };
        var trash = new Button { Text = "🗑", FontSize = 18, BackgroundColor = Colors.Transparent, TextColor = Gray, WidthRequest = 40, Padding = 0 };
        var more = new Button { Text = "⋮", FontSize = 20, BackgroundColor = Colors.Transparent, TextColor = Gray, WidthRequest = 40, Padding = 0 };

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Auto), new(GridLength.Auto), new(), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto)
            },
            ColumnSpacing = 8,
            Padding = new Thickness(12, 10),
            BackgroundColor = Colors.White
        };
        AddAt(header, back, 0, 0);
        AddAt(header, avatar, 1, 0);
        AddAt(header, info, 2, 0);
        AddAt(header, icon, 3, 0);
        AddAt(header, trash, 4, 0);
        AddAt(header, more, 5, 0);

        _messagesList.ItemTemplate = new DataTemplate(() =>
        {
            var text = new Label { FontSize = 14, LineBreakMode = LineBreakMode.WordWrap, TextColor = Colors.Black };
            text.SetBinding(Label.TextProperty, nameof(DemoMessage.Text));
            var time = new Label { FontSize = 11, TextColor = Gray, HorizontalTextAlignment = TextAlignment.End, Margin = new Thickness(0, 4, 0, 0) };
            time.SetBinding(Label.TextProperty, nameof(DemoMessage.Time));

            var bubble = new Border
            {
                StrokeThickness = 0,
                Padding = new Thickness(12, 8),
                MaximumWidthRequest = 520,
                Content = new VerticalStackLayout { Spacing = 2, Children = { text, time } }
            };
            bubble.StrokeShape = new RoundRectangle { CornerRadius = 12 };
            bubble.SetBinding(Border.BackgroundColorProperty, new Binding(nameof(DemoMessage.Out), converter: new OutBubbleConverter()));
            bubble.SetBinding(View.HorizontalOptionsProperty, new Binding(nameof(DemoMessage.Out), converter: new OutAlignConverter()));
            bubble.SetBinding(View.MarginProperty, new Binding(nameof(DemoMessage.Out), converter: new OutMarginConverter()));
            return bubble;
        });
        _messagesList.BackgroundColor = ChatBg;
        _messagesList.VerticalScrollBarVisibility = ScrollBarVisibility.Never;

        _input.Placeholder = "Сообщение";
        _input.FontSize = 14;
        _input.BackgroundColor = Light;
        _input.TextColor = Colors.Black;
        _input.VerticalOptions = LayoutOptions.Center;

        var attach = new Button { Text = "📎", FontSize = 20, BackgroundColor = Colors.Transparent, TextColor = Gray, WidthRequest = 40, Padding = 0 };
        var emoji = new Button { Text = "🙂", FontSize = 20, BackgroundColor = Colors.Transparent, TextColor = Gray, WidthRequest = 36, Padding = 0 };
        var send = new Button
        {
            Text = "➤",
            FontSize = 20,
            WidthRequest = 48,
            HeightRequest = 48,
            Padding = 0,
            CornerRadius = 24,
            BackgroundColor = Blue,
            TextColor = Colors.White,
            VerticalOptions = LayoutOptions.Center
        };
        send.Clicked += (_, _) => Send();

        var inputWrapper = new Grid { ColumnDefinitions = new ColumnDefinitionCollection { new(), new(GridLength.Auto) }, ColumnSpacing = 4 };
        inputWrapper.Children.Add(_input);
        inputWrapper.Children.Add(emoji);
        Grid.SetColumn(emoji, 1);

        var inputBar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new(GridLength.Auto), new(), new(GridLength.Auto)
            },
            ColumnSpacing = 8,
            Padding = new Thickness(12, 10),
            BackgroundColor = Colors.White
        };
        AddAt(inputBar, attach, 0, 0);
        AddAt(inputBar, inputWrapper, 1, 0);
        AddAt(inputBar, send, 2, 0);

        _chatPanel.Children.Add(header);
        Grid.SetRow(header, 0);
        _chatPanel.Children.Add(_messagesList);
        Grid.SetRow(_messagesList, 1);
        _chatPanel.Children.Add(inputBar);
        Grid.SetRow(inputBar, 2);

    }

    private void SelectChat(DemoChat chat)
    {
        _current = chat;
        chat.Unread = 0;

        _demoAvatarText.Text = chat.Initials;
        _demoAvatarText.BackgroundColor = chat.AvatarColor;
        _demoName.Text = chat.Name;
        _demoStatus.Text = chat.Status;

        _visibleMessages.Clear();
        foreach (var message in chat.Messages) _visibleMessages.Add(message);
        _chatList.ItemsSource = null;
        _chatList.ItemsSource = _chats;

        ShowChat();
        _ = Task.Run(async () =>
        {
            await Task.Delay(60);
            MainThread.BeginInvokeOnMainThread(() =>
                _messagesList.ScrollTo(index: Math.Max(0, _visibleMessages.Count - 1),
                    position: ScrollToPosition.End, animate: false));
        });
    }

    private void ShowChat()
    {
        if (!_isMobile) return;
        _showChat = true;
        _sidebar.IsVisible = false;
        _chatPanel.IsVisible = true;
    }

    private void ShowList()
    {
        if (!_isMobile) return;
        _showChat = false;
        _sidebar.IsVisible = true;
        _chatPanel.IsVisible = false;
    }

    private void Send()
    {
        var text = _input.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text) || _current is null) return;

        var now = DateTime.Now;
        var message = M(text, $"{now.Hour:00}:{now.Minute:00}", true);
        _current.Messages.Add(message);
        _visibleMessages.Add(message);
        _current.LastMessage = text;
        _current.Time = message.Time;

        _input.Text = string.Empty;
        _chatList.ItemsSource = null;
        _chatList.ItemsSource = _chats;
        _messagesList.ScrollTo(index: _visibleMessages.Count - 1,
            position: ScrollToPosition.End, animate: true);
    }

    private sealed class PositiveToBoolConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is int number && number > 0;

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotImplementedException();
    }

    private sealed class OutBubbleConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is bool outMsg && outMsg ? OutBg : Colors.White;

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotImplementedException();
    }

    private sealed class OutAlignConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is bool outMsg && outMsg ? LayoutOptions.End : LayoutOptions.Start;

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotImplementedException();
    }

    private sealed class OutMarginConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is bool outMsg && outMsg
                ? new Thickness(60, 4, 12, 4)
                : new Thickness(12, 4, 60, 4);

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotImplementedException();
    }
}
