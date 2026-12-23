#if ANDROID
using System;
using System.Linq;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Speech;
using AndroidX.Core.Content;
using Microsoft.Maui.ApplicationModel;

namespace SecureChat.App.Services;

/// <summary>
/// Локальная расшифровка через системный распознаватель Android.
/// Поддерживается не на всех устройствах: если ANN не принимает файл,
/// возвращается понятная ошибка вместо отправки аудиа в сеть.
/// </summary>
public sealed class VoiceTranscriberAndroid : IVoiceTranscriber
{
    public const int RequestCode = 7788;
    private const string ExtraAudioSource = "android.speech.extra.AUDIO_SOURCE";
    private const string ExtraPreferOffline = "android.speech.extra.PREFER_OFFLINE";

    internal static TaskCompletionSource<VoiceTranscriptionResult>? Pending;

    public async Task<VoiceTranscriptionResult> TranscribeAsync(
        byte[] audio,
        string language = "ru-RU")
    {
        if (audio is not { Length: > 0 })
        {
            return VoiceTranscriptionResult.Fail("Пустой аудиофайл.");
        }

        try
        {
            var context = Android.App.Application.Context;
            var directory = System.IO.Path.Combine(context.CacheDir!.AbsolutePath, "transcribe");
            System.IO.Directory.CreateDirectory(directory);
            var path = System.IO.Path.Combine(
                directory,
                $"voice-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.m4a");
            await System.IO.File.WriteAllBytesAsync(path, audio);

            var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(
                context,
                $"{context.PackageName}.fileprovider",
                new Java.IO.File(path));
            var intent = new Intent(RecognizerIntent.ActionRecognizeSpeech);
            var targetLanguage = string.IsNullOrWhiteSpace(language) ? "ru-RU" : language;
            intent.PutExtra(RecognizerIntent.ExtraLanguage, targetLanguage);
            intent.PutExtra(ExtraPreferOffline, true);
            intent.PutExtra(ExtraAudioSource, uri);
            intent.PutExtra(RecognizerIntent.ExtraPartialResults, false);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);

            var pending = new TaskCompletionSource<VoiceTranscriptionResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            Pending = pending;
            Platform.CurrentActivity?.StartActivityForResult(intent, RequestCode);
            if (Platform.CurrentActivity is null)
            {
                Pending = null;
                return VoiceTranscriptionResult.Fail("Нет активного экрана для распознавания.");
            }

            var completed = await Task.WhenAny(pending.Task, Task.Delay(TimeSpan.FromSeconds(30)));
            if (completed != pending.Task)
            {
                Pending = null;
                return VoiceTranscriptionResult.Fail("Распознаватель не ответил вовремя.");
            }

            return await pending.Task;
        }
        catch (Exception ex)
        {
            Pending = null;
            return VoiceTranscriptionResult.Fail(ex.Message);
        }
    }

    internal static void Complete(Result resultCode, Intent? data)
    {
        var pending = Pending;
        Pending = null;
        if (pending is null)
        {
            return;
        }

        if (resultCode != Result.Ok || data is null)
        {
            pending.TrySetResult(VoiceTranscriptionResult.Fail("Распознавание отменено."));
            return;
        }

        var results = data.GetStringArrayListExtra(RecognizerIntent.ExtraResults);
        var text = results?.FirstOrDefault();
        pending.TrySetResult(
            string.IsNullOrWhiteSpace(text)
                ? VoiceTranscriptionResult.Fail("Речь не распознана.")
                : VoiceTranscriptionResult.Ok(text!.Trim()));
    }
}
#endif
