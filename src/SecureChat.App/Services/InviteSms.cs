using Microsoft.Maui.ApplicationModel.Communication;

namespace SecureChat.App.Services;

/// <summary>Отправка приглашения через системное SMS-приложение.</summary>
public static class InviteSms
{
    public static bool IsSupported
    {
        get
        {
            try { return Sms.Default.IsComposeSupported; }
            catch { return false; }
        }
    }

    public static async Task<bool> TrySendAsync(string text)
    {
        if (!IsSupported || string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            await Sms.Default.ComposeAsync(new SmsMessage { Body = text });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
