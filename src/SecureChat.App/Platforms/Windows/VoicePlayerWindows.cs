#if WINDOWS
using System;
using System.Threading.Tasks;
using Microsoft.Maui.ApplicationModel;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace SecureChat.App.Services;

/// <summary>Воспроизведение голосовых на Windows через WinRT MediaPlayer.</summary>
public sealed class VoicePlayerWindows : IVoicePlayer
{
    private Windows.Media.Playback.MediaPlayer? _player;

    public bool IsPlaying => _player?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
    public double PositionSeconds => _player?.PlaybackSession.Position.TotalSeconds ?? 0;
    public double DurationSeconds => _player?.PlaybackSession.NaturalDuration.TotalSeconds ?? 0;

    private double _volume = 1.0;
    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0.0, 1.0);
            try { if (_player is not null) _player.Volume = _volume; } catch { }
        }
    }

    private double _playbackRate = 1.0;
    public double PlaybackRate
    {
        get => _playbackRate;
        set
        {
            _playbackRate = Math.Clamp(value, 0.5, 3.0);
            var session = _player?.PlaybackSession;
            if (session is not null)
            {
                try
                {
                    session.PlaybackRate = _playbackRate;
                }
                catch
                {
                    // Плеер может не поддерживать выбранную скорость.
                }
            }
        }
    }

    public event EventHandler? Completed;
    public event EventHandler? PlayRequested;
    public event EventHandler? PauseRequested;
    public event EventHandler? NextRequested;
    public event EventHandler? PreviousRequested;

    private Windows.Media.SystemMediaTransportControls? _smtc;

    public async Task<bool> OpenAsync(string path)
    {
        var player = new Windows.Media.Playback.MediaPlayer
        {
            AutoPlay = false
        };

        var opened = new TaskCompletionSource();
        void OnOpened(MediaPlayer sender, object args) => opened.TrySetResult();
        void OnFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args) =>
            opened.TrySetException(new InvalidOperationException(
                string.IsNullOrWhiteSpace(args.ErrorMessage)
                    ? "Windows не смогла открыть аудиофайл."
                    : args.ErrorMessage));

        player.MediaOpened += OnOpened;
        player.MediaFailed += OnFailed;

        try
        {
            player.Source = MediaSource.CreateFromUri(new Uri(path));
        }
        catch
        {
            player.MediaOpened -= OnOpened;
            player.MediaFailed -= OnFailed;
            player.Dispose();
            throw;
        }

        try
        {
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (TimeoutException)
        {
            // Длительность подтянется через инлайн-таймер (250 мс).
        }
        finally
        {
            player.MediaOpened -= OnOpened;
            player.MediaFailed -= OnFailed;
        }

        player.MediaEnded += (_, _) =>
        {
            SetSmtcStatus(Windows.Media.MediaPlaybackStatus.Stopped);
            Completed?.Invoke(this, EventArgs.Empty);
        };
        player.MediaFailed += (_, _) => Completed?.Invoke(this, EventArgs.Empty);

        _player = player;
        try { player.Volume = _volume; } catch { }
        SetupSmtc(player);
        return true;
    }

    private void SetupSmtc(MediaPlayer player)
    {
        try
        {
            var smtc = player.SystemMediaTransportControls;
            smtc.IsEnabled = true;
            smtc.IsPlayEnabled = true;
            smtc.IsPauseEnabled = true;
            smtc.IsNextEnabled = true;
            smtc.IsPreviousEnabled = true;
            smtc.ButtonPressed += OnSmtcButtonPressed;
            smtc.PlaybackStatus = Windows.Media.MediaPlaybackStatus.Paused;
            _smtc = smtc;
        }
        catch
        {
            // Системные медиакнопки недоступны — плеер работает как раньше.
        }
    }

    private void OnSmtcButtonPressed(
        Windows.Media.SystemMediaTransportControls sender,
        Windows.Media.SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        switch (args.Button)
        {
            case Windows.Media.SystemMediaTransportControlsButton.Play:
                PlayRequested?.Invoke(this, EventArgs.Empty);
                break;
            case Windows.Media.SystemMediaTransportControlsButton.Pause:
                PauseRequested?.Invoke(this, EventArgs.Empty);
                break;
            case Windows.Media.SystemMediaTransportControlsButton.Next:
                NextRequested?.Invoke(this, EventArgs.Empty);
                break;
            case Windows.Media.SystemMediaTransportControlsButton.Previous:
                PreviousRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private void SetSmtcStatus(Windows.Media.MediaPlaybackStatus status)
    {
        try
        {
            if (_smtc is not null)
            {
                _smtc.PlaybackStatus = status;
            }
        }
        catch
        {
            // Состояние кнопок не критично для воспроизведения.
        }
    }

    public void Play()
    {
        if (_player is not null &&
            _player.PlaybackSession.PlaybackState != MediaPlaybackState.Playing)
        {
            _player.Play();
            SetSmtcStatus(Windows.Media.MediaPlaybackStatus.Playing);
        }
    }

    public void Pause()
    {
        if (_player is not null &&
            _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            _player.Pause();
            SetSmtcStatus(Windows.Media.MediaPlaybackStatus.Paused);
        }
    }

    public void SeekSeconds(double seconds)
    {
        if (_player?.PlaybackSession is { } session && session.CanSeek)
        {
            var max = session.NaturalDuration;
            var target = max > TimeSpan.Zero
                ? TimeSpan.FromSeconds(Math.Clamp(seconds, 0, max.TotalSeconds))
                : TimeSpan.FromSeconds(Math.Max(0, seconds));

            session.Position = target;
        }
    }

    public void Release()
    {
        var player = _player;
        _player = null;
        SetSmtcStatus(Windows.Media.MediaPlaybackStatus.Stopped);
        try
        {
            if (_smtc is not null)
            {
                _smtc.ButtonPressed -= OnSmtcButtonPressed;
                _smtc.IsEnabled = false;
                _smtc = null;
            }
        }
        catch
        {
        }
        if (player is null)
        {
            return;
        }

        try
        {
            player.Dispose();
        }
        catch
        {
        }
    }
}
#endif
