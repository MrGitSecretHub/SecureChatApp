using SecureChat.App.Pages;

namespace SecureChat.App.Services;

/// <summary>Обработка отложенных ссылок securechat:// и https://.../invite|u/...</summary>
public static class InviteLinkHandler
{
    public static async Task TryProcessPendingAsync(
        Page host,
        SpaceService spaces,
        Func<string, Task>? openChat = null)
    {
        if (!App.HasPendingLink)
        {
            return;
        }

        var link = App.TakePendingLink();
        if (link is null)
        {
            return;
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(link.InvalidRaw))
            {
                await host.DisplayAlert(
                    Loc.T("rs_135", "Приглашение"),
                    Loc.T("deeplink_invalid", "Ссылка недействительна или не поддерживается."),
                    "OK");
                return;
            }

            if (link.CallLink is { } callLink)
            {
                var joined = await AppServices.Get<CallService>().JoinLinkCallAsync(callLink);
                if (!joined)
                {
                    await host.DisplayAlert(
                        Loc.T("call_link_title", "Звонок по ссылке"),
                        Loc.T("call_link_join_failed", "Не удалось присоединиться к звонку. Возможно, уже идёт другой звонок или ссылка устарела."),
                        "OK");
                }
                return;
            }

            if (link.Target is { } target)
            {
                await OpenTargetAsync(host, spaces, target);
                return;
            }

            if (!string.IsNullOrWhiteSpace(link.Username))
            {
                if (openChat is not null)
                {
                    await openChat(link.Username);
                }
                else
                {
                    await host.Navigation.PushAsync(new ChatPage(link.Username));
                }
                return;
            }

            if (string.IsNullOrWhiteSpace(link.InviteToken))
            {
                return;
            }

            await JoinByInviteAsync(host, spaces, link.InviteToken);
        }
        catch (Exception ex)
        {
            await host.DisplayAlert(
                Loc.T("rs_135", "Приглашение"),
                ex.Message,
                "OK");
        }
    }

    private static async Task OpenTargetAsync(
        Page host,
        SpaceService spaces,
        DeepLinkTarget target)
    {
        if (string.Equals(target.ChatKind, "11", StringComparison.Ordinal))
        {
            await host.Navigation.PushAsync(new ChatPage(target.ChatId, target.MessageId));
            return;
        }

        var space = (await spaces.ListAsync()).FirstOrDefault(item =>
            string.Equals(item.Id, target.ChatId, StringComparison.Ordinal));
        if (space is null)
        {
            await host.DisplayAlert(
                Loc.T("rs_135", "Приглашение"),
                Loc.T("deeplink_chat_unavailable", "Чат или пространство недоступно."),
                "OK");
            return;
        }

        await host.Navigation.PushAsync(new SpaceChatPage(
            space.Id,
            space.Name,
            space.Type,
            space.CanPost,
            target.TopicId,
            target.MessageId));
    }

    private static async Task JoinByInviteAsync(
        Page host,
        SpaceService spaces,
        string inviteToken)
    {
        var info = await spaces.GetInviteInfoAsync(inviteToken);
        if (info is null || info.RevokedAtUnixMs > 0)
        {
            await host.DisplayAlert(
                Loc.T("rs_135", "Приглашение"),
                Loc.T("invite_invalid", "Приглашение недействительно или отозвано."),
                "OK");
            return;
        }

        var confirmed = await host.DisplayAlert(
            Loc.T("rs_135", "Приглашение"),
            string.Format(Loc.T("invite_join_confirm", "Вступить в «{0}»?"), info.SpaceName),
            Loc.T("dg_014", "Вступить"),
            Loc.T("common_cancel", "Отмена"));
        if (!confirmed)
        {
            return;
        }

        var result = await spaces.JoinByInviteAsync(inviteToken);
        if (result.Success && result.Space is { } space)
        {
            await host.DisplayAlert(
                Loc.T("rs_135", "Приглашение"),
                string.Format(Loc.T("dg_016", "Вы вступили в «{0}»."), space.Name),
                "OK");
            await host.Navigation.PushAsync(new SpaceChatPage(
                space.Id, space.Name, space.Type, space.CanPost));
            return;
        }

        await host.DisplayAlert(
            Loc.T("rs_135", "Приглашение"),
            Loc.T("invite_invalid", "Приглашение недействительно или отозвано."),
            "OK");
    }
}
