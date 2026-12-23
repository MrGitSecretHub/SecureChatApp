using System;
using System.Globalization;

namespace SecureChat.App.Views;

/// <summary>Конвертер: bool IsPlaying → иконка кнопки (пауза / воспроизведение).</summary>
public sealed class PausePlayConverter : IValueConverter
{
    private static readonly ImageSource PlayIcon = ImageSource.FromFile("icon_play_white.png");
    private static readonly ImageSource PauseIcon = ImageSource.FromFile("icon_pause_white.png");

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b && b ? PauseIcon : PlayIcon;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
