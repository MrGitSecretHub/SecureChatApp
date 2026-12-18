namespace SecureChat.App.Services;

/// <summary>Встроенные собственные рингтоны звонков SecureChat.</summary>
public static class CallRingtones
{
    public const string DefaultId = "call_classic";

    public static readonly string[] Ids =
    {
        "call_classic",
        "call_pulse",
        "call_crystal"
    };

    public static string Normalize(string? id) =>
        !string.IsNullOrWhiteSpace(id) && Ids.Contains(id, StringComparer.OrdinalIgnoreCase)
            ? id
            : DefaultId;

    public static string EffectiveId =>
        Normalize(AppServices.Get<AppSession>().CallRingtoneId);

    public static string NameOf(string id) => Normalize(id) switch
    {
        "call_pulse" => Loc.T("call_ringtone_pulse", "Импульс"),
        "call_crystal" => Loc.T("call_ringtone_crystal", "Кристалл"),
        _ => Loc.T("call_ringtone_classic", "Классический")
    };
}
