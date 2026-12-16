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

        var (inviteToken, username) = App.TakePendingLink();
        try
        {
            if (!string.IsNullOrWhiteSpace(username))
            {
                if (openChat is not null)
                {
                    await openChat(username);
                }
                else
                {
                    await host.Navigation.PushAsync(new ChatPage(username));
                }
                return;
            }

            if (string.IsNullOrWhiteSpace(inviteToken))
            {
                return;
            }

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
        catch (Exception ex)
        {
            await host.DisplayAlert(
                Loc.T("rs_135", "Приглашение"),
                ex.Message,
                "OK");
        }
    }
}
