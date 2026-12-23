#if WINDOWS
using System;
using System.Globalization;
using System.IO;
using Microsoft.Maui.Storage;
using System.Speech.Recognition;
using System.Threading.Tasks;
using Windows.Media;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace SecureChat.App.Services;

/// <summary>
/// Локальная расшифровка на Windows через SAPI (System.Speech).
///Перед распознаванием m4a перекодируется в 16 кГц/моно/16 бит WAV.
/// </summary>
public sealed class VoiceTranscriberWindows : IVoiceTranscriber
{
    public async Task<VoiceTranscriptionResult> TranscribeAsync(
        byte[] audio,
        string language = "ru-RU")
    {
        if (audio is not { Length: > 0 })
        {
            return VoiceTranscriptionResult.Fail("Пустой аудиофайл.");
        }

        var directory = Path.Combine(FileSystem.AppDataDirectory, "transcribe");
        Directory.CreateDirectory(directory);
        var id = Guid.NewGuid().ToString("N");
        var sourcePath = Path.Combine(directory, $"{id}.m4a");
        var wavPath = Path.Combine(directory, $"{id}.wav");

        try
        {
            await File.WriteAllBytesAsync(sourcePath, audio);
            await File.WriteAllBytesAsync(wavPath, Array.Empty<byte>());

            var source = await StorageFile.GetFileFromPathAsync(sourcePath);
            var target = await StorageFile.GetFileFromPathAsync(wavPath);
            var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Auto);
            profile.Audio = AudioEncodingProperties.CreatePcm(16000, 1, 16);
            var transcoder = new MediaTranscoder();
            var prepared = await transcoder.PrepareFileTranscodeAsync(source, target, profile);
            await prepared.TranscodeAsync();

            var culture = new CultureInfo(string.IsNullOrWhiteSpace(language) ? "ru-RU" : language);
            var installed = SpeechRecognitionEngine.InstalledRecognizers();
            var recognizer = installed.FirstOrDefault(item => item.Culture.Equals(culture)) ??
                             installed.FirstOrDefault(item => item.Culture.TwoLetterISOLanguageName ==
                                 culture.TwoLetterISOLanguageName);
            if (recognizer is null)
            {
                return VoiceTranscriptionResult.Fail(
                    Loc.T("voice_transcribe_lang_missing",
                        "Не установлен язык распознавания речи в Windows. Добавьте русский язык: Параметры → Время и язык → Речь."));
            }

            using var engine = new SpeechRecognitionEngine(recognizer.Culture);
            engine.LoadGrammar(new DictationGrammar());
            engine.SetInputToWaveFile(wavPath);
            var result = engine.Recognize();
            return VoiceTranscriptionResult.Ok(result?.Text?.Trim() ?? string.Empty);
        }
        catch (Exception ex)
        {
            var message = ex.Message.Contains("culture", StringComparison.OrdinalIgnoreCase) ||
                          ex.Message.Contains("language", StringComparison.OrdinalIgnoreCase)
                ? "Не установлен языковой пакет распознавания речи."
                : ex.Message;
            return VoiceTranscriptionResult.Fail(message);
        }
        finally
        {
            TryDelete(sourcePath);
            TryDelete(wavPath);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Временный файл удалит система.
        }
    }
}
#endif
