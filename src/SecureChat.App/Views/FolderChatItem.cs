namespace SecureChat.App.Views;

/// <summary>Строка «Чаты в папке» на странице редактирования папки.</summary>
public sealed class FolderChatItem
{
    public FolderChatItem(string username, bool isChecked, string displayName = "")
    {
        Username = username;
        IsChecked = isChecked;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? username : displayName;
    }

    /// <summary>Внутренний логин — ключ папки.</summary>
    public string Username { get; }

    /// <summary>Отображаемое имя (ник, иначе @тег/логин).</summary>
    public string DisplayName { get; }

    public bool IsChecked { get; set; }
}
