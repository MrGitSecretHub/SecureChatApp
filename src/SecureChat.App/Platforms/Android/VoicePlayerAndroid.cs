#if ANDROID
using System;
using System.Threading.Tasks;
using Android.Content;
using Android.Media;
using Android.Media.Session;

namespace SecureChat.App.Services;

/// <summary>Воспроизведение голосовых через Android MediaPlayer + системные медиакнопки.</summary>
public sealed class VoicePlayerAndroid : IVoicePlayer
{
    private Android.Media.MediaPlayer? _player;
    private AudioManager? _audioManager;
    private MediaSession? _session;
    private bool _focusRequested;
    private string _title = string.Empty;

    public bool IsPlaying => _player?.IsPlaying ?? false;
    public double PositionSeconds => _player?.CurrentPosition / 1000.0 ?? 0;
    public double DurationSeconds => _player?.Duration / 1000.0 ?? 0;

    private double _volume = 1.0;
    public double Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0.0, 1.0);
            try { _player?.SetVolume((float)_volume, (float)_volume); } catch { }
        }
    }

    private double _playbackRate = 1.0;
    public double PlaybackRate
    {
        get => _playbackRate;
        set
        {
            _playbackRate = Math.Clamp(value, 0.5, 3.0);
            if (_player is not null)
            {
                var parameters = new Android.Media.PlaybackParams();
                parameters.SetSpeed((float)_playbackRate);
                parameters.SetPitch(1f);
                _player.PlaybackParams = parameters;
            }
        }
    }

    public event EventHandler? Completed;
    public event EventHandler? PlayRequested;
    public event EventHandler? PauseRequested;
    public event EventHandler? NextRequested;
    public event EventHandler? PreviousRequested;

    public Task<bool> OpenAsync(string path)
    {
        try { _title = System.IO.Path.GetFileName(path); } catch { _title = string.Empty; }
        var player = new Android.Media.MediaPlayer();
        try
        {
            try
            {
                player.SetWakeMode(Android.App.Application.Context, Android.OS.WakeLockFlags.Partial);
            }
            catch { }
            player.SetDataSource(path);
            player.Prepare();
        }
        catch
        {
            try { player.Release(); } catch { }
            throw;
        }

        player.Completion += (_, _) =>
        {
            SetPlaybackState(PlaybackStateCode.Stopped);
            Completed?.Invoke(this, EventArgs.Empty);
        };
        _player = player;
        try { player.SetVolume((float)_volume, (float)_volume); } catch { }

        SetupSystemControls();
        return Task.FromResult(true);
    }

    private void SetupSystemControls()
    {
        var context = Android.App.Application.Context;
        _audioManager = (AudioManager?)context.GetSystemService(Context.AudioService);
        try
        {
            _audioManager?.RequestAudioFocus(null, Android.Media.Stream.Music, AudioFocus.Gain);
            _focusRequested = true;
        }
        catch
        {
            _focusRequested = false;
        }

        try
        {
            _session = new MediaSession(context, "SecureChatVoice");
            _session.SetCallback(new SessionCallback(this));
            _session.SetFlags(
                MediaSession.FlagHandlesMediaButtons |
                MediaSession.FlagHandlesTransportControls);
            SetPlaybackState(PlaybackStateCode.Paused);
        }
        catch
        {
            // Наушники и системные кнопки не доступны — плеер работает как раньше.
        }
    }

    private void SetPlaybackState(PlaybackStateCode state)
    {
        try
        {
            var position = _player?.CurrentPosition ?? 0;
            var builder = new PlaybackState.Builder()
                .SetState(state, position, 1f, 0);
            _session?.SetPlaybackState(builder.Build());
        }
        catch
        {
            // Состояние кнопок не критично для воспроизведения.
        }
    }

    private sealed class SessionCallback : MediaSession.Callback
    {
        private readonly VoicePlayerAndroid _owner;
        public SessionCallback(VoicePlayerAndroid owner) => _owner = owner;

        public override void OnPlay() => _owner.PlayRequested?.Invoke(_owner, EventArgs.Empty);
        public override void OnPause() => _owner.PauseRequested?.Invoke(_owner, EventArgs.Empty);
        public override void OnSkipToNext() => _owner.NextRequested?.Invoke(_owner, EventArgs.Empty);
        public override void OnSkipToPrevious() => _owner.PreviousRequested?.Invoke(_owner, EventArgs.Empty);
        public override void OnStop() => _owner.PauseRequested?.Invoke(_owner, EventArgs.Empty);
    }

    public void Play()
    {
        _player?.Start();
        SetPlaybackState(PlaybackStateCode.Playing);
        try
        {
            VoicePlaybackForegroundService.Start(Android.App.Application.Context, _title);
        }
        catch { }
    }

    public void Pause()
    {
        if (_player?.IsPlaying ?? false)
        {
            _player.Pause();
        }
        SetPlaybackState(PlaybackStateCode.Paused);
        try
        {
            VoicePlaybackForegroundService.Stop(Android.App.Application.Context);
        }
        catch { }
    }

    public void SeekSeconds(double seconds)
    {
        if (_player is null)
        {
            return;
        }

        var ms = (int)Math.Clamp(seconds * 1000.0, 0, Math.Max(_player.Duration, 0));
        _player.SeekTo(ms);
    }

    public void Release()
    {
        try
        {
            VoicePlaybackForegroundService.Stop(Android.App.Application.Context);
        }
        catch { }
        var player = _player;
        _player = null;
        if (player is not null)
        {
            try { player.Stop(); } catch { }
            try { player.Release(); } catch { }
        }

        try
        {
            _session?.Release();
        }
        catch { }
        _session = null;

        try
        {
            _audioManager?.AbandonAudioFocus(null);
        }
        catch { }
        _focusRequested = false;
    }
}
#endif
