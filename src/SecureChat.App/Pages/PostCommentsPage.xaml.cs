using SecureChat.Core.Net;
using System.Collections.ObjectModel;
using Microsoft.Maui.ApplicationModel;
using SecureChat.App.Services;
using SecureChat.App.Views;
using SecureChat.Core.Contracts;

namespace SecureChat.App.Pages;

/// <summary>
/// Комментарии к посту канала. Комментарий — обычное зашифрованное сообщение
/// пространства с CommentToMessageId: на сервере нет отдельной сущности,
/// а лента такие сообщения не показывает.
/// </summary>
public partial class PostCommentsPage : ContentPage
{
    private readonly SpaceService _spaces = AppServices.Get<SpaceService>();
    private readonly LocalStore _localStore = AppServices.Get<LocalStore>();
    private readonly ChatManager _chat = AppServices.Get<ChatManager>();
    private readonly ObservableCollection<SpaceMessageVm> _comments = new();
    private readonly string _spaceId;
    private readonly string? _topicId;
    private readonly string _postId;
    private string _myUserId = string.Empty;
    private bool _canModerate;
    private List<SpaceMemberDto> _members = new();

    public PostCommentsPage(
        string spaceId,
        string? topicId,
        string postId,
        string postAuthor,
        string postPreview)
    {
        InitializeComponent();
        _spaceId = spaceId;
        _topicId = topicId;
        _postId = postId;

        CommentsView.ItemsSource = _comments;
        PostPreviewLabel.Text =
            string.Format(Loc.T("uc_015"), postAuthor, Shorten(postPreview, 160));
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _spaces.Subscribe();
        _spaces.SpaceMessageReceived += OnSpaceMessageReceived;
        _spaces.SpaceMessageDeleted += OnSpaceMessageDeleted;
        _chat.ProfileUpdated += OnProfileUpdated;
        _myUserId = AppServices.Get<AppSession>().User?.Id ?? string.Empty;
        RefreshSenderNameColors();
        await LoadAsync();
    }

    /// <summary>Перекрашивает имена своих комментариев после изменения
    /// настройки «Цвет вашего имени».</summary>
    private void RefreshSenderNameColors()
    {
        if (Application.Current?.Resources["SenderNameColor"] is not Color nameColor)
        {
            return;
        }

        foreach (var comment in _comments)
        {
            if (comment.IsMine)
            {
                comment.SenderNameColor = nameColor;
            }
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _spaces.SpaceMessageReceived -= OnSpaceMessageReceived;
        _spaces.SpaceMessageDeleted -= OnSpaceMessageDeleted;
        _chat.ProfileUpdated -= OnProfileUpdated;
    }

    private void OnProfileUpdated(UserProfileDto profile) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (profile is null || string.IsNullOrWhiteSpace(profile.Id))
            {
                return;
            }

            var idx = _members.FindIndex(member =>
                string.Equals(member.UserId, profile.Id, StringComparison.Ordinal));
            var username = idx >= 0 ? _members[idx].Username : profile.Username;
            if (idx >= 0)
            {
                var old = _members[idx];
                _members[idx] = new SpaceMemberDto
                {
                    UserId = old.UserId,
                    Username = old.Username,
                    Tag = string.IsNullOrWhiteSpace(profile.Tag) ? old.Username : profile.Tag!,
                    DisplayName = profile.Nickname ?? string.Empty,
                    Role = old.Role,
                    CanPost = old.CanPost,
                    OnlineStatus = old.OnlineStatus,
                    SigningPublicKey = old.SigningPublicKey,
                    MutedUntilUnixMs = old.MutedUntilUnixMs
                };
                CommentEntry.SetMembers(MentionTags());
                SpaceMessageVm.SetFallbackMembers(_spaceId, MentionTokens());
            }

            var display = idx >= 0
                ? ResolveMemberName(username)
                : !string.IsNullOrWhiteSpace(profile.Nickname)
                    ? profile.Nickname!
                    : "@" + (string.IsNullOrWhiteSpace(profile.Tag) ? username : profile.Tag!);
            foreach (var comment in _comments)
            {
                if (string.Equals(comment.SenderId, profile.Id, StringComparison.Ordinal) ||
                    string.Equals(comment.SenderUsername, username, StringComparison.OrdinalIgnoreCase))
                {
                    comment.SetSenderDisplay(display, display);
                }
            }
        });

    private async Task LoadAsync()
    {
        try
        {
            var members = await _spaces.GetMembersAsync(_spaceId);
            _members = members;
            CommentEntry.SetMembers(MentionTags());

            // Для подсветки @упоминаний и меню в комментариях.
            SpaceMessageVm.SetFallbackMembers(_spaceId, MentionTokens());


            _canModerate = members.Any(member =>
                string.Equals(member.UserId, _myUserId, StringComparison.Ordinal) &&
                (member.Role == SpaceRoles.Owner || member.Role == SpaceRoles.Admin));

            var source = new List<(SpaceMessageDto Message, SpaceMessagePayload? Payload)>();
            var cacheItems = new List<(SpaceMessageDto, string)>();
            var fromCache = false;
            try
            {
                var remote = await _spaces.GetMessagesAsync(_spaceId, _topicId);
                if (remote.Count > 0)
                {
                    foreach (var message in remote)
                    {
                        SpaceMessagePayload? payload;
                        try
                        {
                            payload = await _spaces.DecryptPayloadAsync(_spaceId, message);
                        }
                        catch
                        {
                            payload = null;
                        }
                        source.Add((message, payload));
                        if (payload is not null)
                            cacheItems.Add((message, SpacePayloadCodec.Encode(payload)));
                    }
                    if (cacheItems.Count > 0)
                        _ = _localStore.CacheSpaceMessagesAsync(_spaceId, cacheItems);
                }
                else
                {
                    fromCache = true;
                }
            }
            catch
            {
                fromCache = true;
            }

            if (fromCache)
            {
                var cached = await _localStore.GetCachedSpaceMessagesAsync(_spaceId, _topicId);
                source = cached.Select(c => (
                    c.Message,
                    (SpaceMessagePayload?)SpacePayloadCodec.Decode(c.PayloadJson))).ToList();
            }

            var found = new List<SpaceMessageVm>();
            foreach (var (message, payload) in source)
            {
                if (!string.Equals(payload?.CommentToMessageId, _postId, StringComparison.Ordinal))
                {
                    continue;
                }
                found.Add(CreateVm(message, payload!));
            }

            _comments.Clear();
            foreach (var comment in found)
            {
                _comments.Add(comment);
            }

            EmptyLabel.IsVisible = _comments.Count == 0;
            EmptyPanel.IsVisible = EmptyLabel.IsVisible;
            if (EmptyLabel.IsVisible)
            {
                EmptyLabel.Text = $"Комментариев нет. Всего сообщений в пространстве: {source.Count}";
            }
        }
        catch (Exception ex)
        {
            // Ошибку связи показываем тихо, без модального окна.
            if (ConnectionErrors.IsConnectionProblem(ex.Message))
            {
                EmptyLabel.Text = ex.Message;
                EmptyLabel.IsVisible = true;
                EmptyPanel.IsVisible = true;
                return;
            }

            await this.ShowErrorAsync(ex);
        }
    }

    private async void OnRefreshClicked(object sender, EventArgs e) => await LoadAsync();

    private List<string> MentionTags() => _members
        .Select(member => string.IsNullOrWhiteSpace(member.Tag) ? member.Username : member.Tag)
        .Where(tag => !string.IsNullOrWhiteSpace(tag))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private List<string> MentionTokens() => _members
        .SelectMany(member => new[]
        {
            member.Username,
            string.IsNullOrWhiteSpace(member.Tag) ? member.Username : member.Tag
        })
        .Where(name => !string.IsNullOrWhiteSpace(name))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private string ResolveMemberName(string username)
    {
        var member = _members.FirstOrDefault(item =>
            string.Equals(item.Username, username, StringComparison.OrdinalIgnoreCase));
        if (member is null) return username;
        if (!string.IsNullOrWhiteSpace(member.DisplayName)) return member.DisplayName;
        return string.IsNullOrWhiteSpace(member.Tag) ? member.Username : "@" + member.Tag;
    }

    private SpaceMessageVm CreateVm(SpaceMessageDto message, SpaceMessagePayload payload)
    {
        var my = AppServices.Get<AppSession>();
        var vm = SpaceMessageVm.From(message, payload, _myUserId, _canModerate,
            myUsername: my.Username, myTag: my.Tag);
        var senderName = ResolveMemberName(message.SenderUsername);
        vm.Sender = senderName;
        vm.AuthorText = senderName;
        vm.MentionTapped += OnMentionTapped;
        vm.HashtagTapped += OnCommentHashtagTapped;
        vm.LinkTapped += OnLinkTapped;
        return vm;
    }

    private async void OnSpaceMessageReceived(SpaceMessageDto message)
    {
        if (!string.Equals(message.SpaceId, _spaceId, StringComparison.Ordinal))
        {
            return;
        }

        if (_topicId is not null &&
            !string.Equals(message.TopicId, _topicId, StringComparison.Ordinal))
        {
            return;
        }

        var payload = await _spaces.DecryptPayloadAsync(_spaceId, message);
        if (!string.Equals(payload?.CommentToMessageId, _postId, StringComparison.Ordinal))
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_comments.Any(item => item.Id == message.Id))
            {
                return;
            }

            _comments.Add(CreateVm(message, payload!));
            EmptyLabel.IsVisible = false;
            EmptyPanel.IsVisible = false;
        });
    }

    private void OnSpaceMessageDeleted(string spaceId, string messageId)
    {
        if (!string.Equals(spaceId, _spaceId, StringComparison.Ordinal))
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(() =>
        {
            var existing = _comments.FirstOrDefault(item => item.Id == messageId);
            if (existing is not null)
            {
                _comments.Remove(existing);
            }

            EmptyLabel.IsVisible = _comments.Count == 0;
            EmptyPanel.IsVisible = EmptyLabel.IsVisible;
        });
    }

    /// <summary>Отправка комментария: обычное сообщение пространства с CommentToMessageId.</summary>
    private async void OnSendClicked(object sender, EventArgs e)
    {
        var text = CommentEntry.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        CommentEntry.Text = string.Empty;

        try
        {
            var payload = new SpaceMessagePayload
            {
                Kind = "text",
                Text = text,
                CommentToMessageId = _postId,
                Mentions = SpaceMentions.Parse(
                    text,
                    MentionTags())
            };

            var sent = await _spaces.SendPayloadAsync(_spaceId, _topicId, payload);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (sent is not null && !_comments.Any(item => item.Id == sent.Id))
                {
                    _comments.Add(CreateVm(sent, payload));
                }

                EmptyLabel.IsVisible = false;
                EmptyPanel.IsVisible = false;
            });
        }
        catch (Exception ex)
        {
            CommentEntry.Text = text;
            await this.ShowErrorAsync(ex);
        }
    }

    /// <summary>Удаление комментария: свой или при правах модератора.</summary>
    private async void OnCommentDeleteClicked(object sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: SpaceMessageVm comment })
        {
            return;
        }

        var choice = await DisplayActionSheet(
            Loc.T("dg_076", "Удалить комментарий?"),
            Loc.T("common_cancel", "Отмена"),
            null,
            Loc.T("common_delete", "Удалить"));
        if (choice != Loc.T("common_delete", "Удалить"))
        {
            return;
        }

        try
        {
            var deleted = await _spaces.DeleteMessageAsync(_spaceId, comment.Id);
            if (!deleted)
            {
                await DisplayAlert(Loc.T("common_error", "Ошибка"), Loc.T("uc_046", "Не удалось удалить комментарий."), "OK");
            }
        }
        catch (Exception ex)
        {
            await this.ShowErrorAsync(ex);
        }
    }

    /// <summary>Реакция на комментарий: та же панель эмодзи, что и в ленте.</summary>
    private async void OnCommentReactClicked(object sender, EventArgs e)
    {
        if (sender is not Button { CommandParameter: SpaceMessageVm comment })
        {
            return;
        }

        var emoji = await DisplayActionSheet(
            Loc.T("uc_063", "Реакция:"),
            Loc.T("common_cancel", "Отмена"),
            null,
            "👍", "❤️", "😂", "😮", "😢", "🔥", "👏", "🙏");
        if (string.IsNullOrWhiteSpace(emoji) || emoji == Loc.T("common_cancel", "Отмена"))
        {
            return;
        }

        try
        {
            await _spaces.SetReactionAsync(_spaceId, comment.Id, emoji, true);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            await this.ShowErrorAsync(ex);
        }
    }

    /// <summary>Нажали @упоминание в комментарии: показываем профиль.</summary>
    private async void OnMentionTapped(SpaceMessageVm comment, string username)
    {
        var session = AppServices.Get<AppSession>();
        var member = _members.FirstOrDefault(item =>
            string.Equals(item.Username, username, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Tag, username.TrimStart('@'), StringComparison.OrdinalIgnoreCase));
        var targetUsername = member?.Username ?? username.TrimStart('@');
        if (string.Equals(targetUsername, session.Username, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(targetUsername, session.Tag, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            await Navigation.PushAsync(new UserProfilePage(targetUsername));
        }
        catch (Exception ex)
        {
            await this.ShowErrorAsync(ex);
        }
    }

    /// <summary>Нажали ссылку в комментарии: открываем во встроенном браузере,
    /// при недоступности — в системном.</summary>
    private async void OnLinkTapped(SpaceMessageVm comment, string url)
    {
        if (url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await Launcher.Default.OpenAsync(url);
            }
            catch
            {
                // Без почтового клиента/телефонии ссылка просто не откроется.
            }

            return;
        }

        try
        {
            await Navigation.PushAsync(new BrowserPage(url));
        }
        catch
        {
            try
            {
                await Browser.Default.OpenAsync(url, BrowserLaunchMode.SystemPreferred);
            }
            catch (Exception ex)
            {
                await DisplayAlert("SecureChat", string.Format(Loc.T("uc_035"), ex.Message), "OK");
            }
        }
    }

    private static string Shorten(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Loc.T("rs_176", "без текста");
        }

        return text.Length <= maxLength ? text : text[..maxLength] + "…";
    }

    private void OnCommentHashtagTapped(object sender, string tag)
    {
        if (!string.IsNullOrWhiteSpace(tag))
        {
            _ = Navigation.PushAsync(new GlobalSearchPage("#" + tag));
        }
    }
}
