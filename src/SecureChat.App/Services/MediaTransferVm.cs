using System.ComponentModel;

namespace SecureChat.App.Services;

/// <summary>Активная загрузка вложения — видна вне чата.</summary>
public sealed class MediaTransferVm : INotifyPropertyChanged
{
    private long _downloaded;
    private string _status = string.Empty;

    public MediaTransferVm(string messageId, string username, string fileName, long total)
    {
        MessageId = messageId;
        Username = username;
        FileName = string.IsNullOrWhiteSpace(fileName) ? "Вложение" : fileName;
        Total = total > 0 ? total : 1;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string MessageId { get; }
    public string Username { get; }
    public string FileName { get; }
    public long Total { get; }

    public long Downloaded
    {
        get => _downloaded;
        private set
        {
            if (_downloaded == value) return;
            _downloaded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Downloaded)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Percent)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProgressText)));
        }
    }

    public string Status
    {
        get => _status;
        set
        {
            if (_status == value) return;
            _status = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
        }
    }

    public int Percent => (int)Math.Clamp(_downloaded * 100 / Total, 0, 100);

    public double Progress => Math.Clamp(_downloaded / (double)Total, 0, 1);

    public string ProgressText => $"{Percent}% · {FormatBytes(_downloaded)} / {FormatBytes(Total)}";

    public void Update(long downloaded) => Downloaded = Math.Clamp(downloaded, 0, Total);

    private static string FormatBytes(long bytes) =>
        bytes >= 1024 * 1024
            ? $"{bytes / (1024.0 * 1024.0):0.0} МБ"
            : $"{bytes / 1024.0:0.0} КБ";
}
