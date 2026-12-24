using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Dispatching;
using SecureChat.App.Services;

namespace SecureChat.App.Services;

/// <summary>Элемент очереди воспроизведения аудио/голосовых сообщений.</summary>
public sealed record VoicePlaybackItem(
    string Id,
    string Title,
    string Subtitle,
    Func<Task<string?>> GetPathAsync,
    Action? OnFinished = null);

/// <summary>Состояние мини-плеера.</summary>
public sealed record VoicePlaybackState(
    string? ItemId,
    string? Title,
    string? Subtitle,
    bool IsPlaying,
    double PositionSeconds,
    double DurationSeconds,
    bool HasNext,
    bool HasPrevious = false,
    bool LoopEnabled = false,
    string SpeedLabel = "1x",
    bool IsMuted = false)
{
    public bool HasItem => !string.IsNullOrWhiteSpace(ItemId);
    public double Progress => DurationSeconds > 0
        ? Math.Clamp(PositionSeconds / DurationSeconds, 0, 1)
        : 0;
}

/// <summary>
/// Очередь воспроизведения аудио: голосовые сообщения, музыка и файлы.
/// Поддерживает предыдущий/следующий трек, скорость, повтор, звук и фоновое воспроизведение.
/// </summary>
public sealed class VoicePlaybackService
{
    private readonly List<VoicePlaybackItem> _queue = new();
    private IVoicePlayer? _player;
    private IDispatcherTimer? _timer;
    private int _index = -1;
    private bool _starting;
    private bool _loopEnabled;
    private bool _muted;

    public VoicePlaybackState State { get; private set; } =
        new(null, null, null, false, 0, 0, false);

    public event EventHandler<VoicePlaybackState>? StateChanged;

    public Task PlayAsync(
        IReadOnlyList<VoicePlaybackItem> queue,
        string itemId,
        bool toggleIfSame = true)
    {
        lock (_queue)
        {
            _queue.Clear();
            _queue.AddRange(queue);
        }

        var index = _queue.FindIndex(item => item.Id == itemId);
        if (index < 0)
        {
            return Task.CompletedTask;
        }

        if (toggleIfSame && _index == index && _player is not null)
        {
            Toggle();
            return Task.CompletedTask;
        }

        return StartIndexAsync(index);
    }

    public void Toggle()
    {
        var player = _player;
        if (player is null || _index < 0 || _index >= _queue.Count)
        {
            return;
        }

        if (player.IsPlaying)
        {
            player.Pause();
            _timer?.Stop();
            _timer = null;
        }
        else
        {
            if (player.DurationSeconds > 0 &&
                player.PositionSeconds >= player.DurationSeconds - 0.25)
            {
                player.SeekSeconds(0);
            }
            player.PlaybackRate = VoicePlaybackSpeed.Current;
            player.Play();
            StartTimer();
        }
        RaiseState();
    }

    public Task NextAsync() =>
        _index >= 0 && _index + 1 < _queue.Count
            ? StartIndexAsync(_index + 1)
            : Task.CompletedTask;

    public Task PreviousAsync()
    {
        var player = _player;
        if (player is not null && player.PositionSeconds > 3.0)
        {
            player.SeekSeconds(0);
            RaiseState();
            return Task.CompletedTask;
        }
        return _index > 0 ? StartIndexAsync(_index - 1) : Task.CompletedTask;
    }

    public void SeekRatio(double ratio)
    {
        var player = _player;
        if (player is null || player.DurationSeconds <= 0)
        {
            return;
        }

        var position = Math.Clamp(ratio, 0, 1) * player.DurationSeconds;
        player.SeekSeconds(position);
        RaiseState();
    }

    public void ApplySpeed()
    {
        if (_player is not null)
        {
            _player.PlaybackRate = VoicePlaybackSpeed.Current;
        }
        RaiseState();
    }

    public void CycleSpeed()
    {
        VoicePlaybackSpeed.Next();
        ApplySpeed();
    }

    public void ToggleLoop()
    {
        _loopEnabled = !_loopEnabled;
        RaiseState();
    }

    public void ToggleMute()
    {
        _muted = !_muted;
        if (_player is not null)
        {
            _player.Volume = _muted ? 0 : 1;
        }
        RaiseState();
    }

    public void Stop()
    {
        StopPlayerOnly();
        lock (_queue)
        {
            _queue.Clear();
        }
        _index = -1;
        RaiseState();
    }

    private async Task StartIndexAsync(int index)
    {
        if (_starting || index < 0 || index >= _queue.Count)
        {
            return;
        }

        _starting = true;
        try
        {
            StopPlayerOnly();
            var item = _queue[index];
            var path = await item.GetPathAsync();
            if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path))
            {
                return;
            }

            var player = CreatePlayer()
                ?? throw new InvalidOperationException("Нет доступного аудиоплеера.");
            await player.OpenAsync(path);
            player.PlaybackRate = VoicePlaybackSpeed.Current;
            player.Volume = _muted ? 0 : 1;
            player.PlayRequested += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_player == player && !player.IsPlaying) Toggle();
            });
            player.PauseRequested += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_player == player && player.IsPlaying) Toggle();
            });
            player.NextRequested += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
            {
                _ = NextAsync();
            });
            player.PreviousRequested += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
            {
                _ = PreviousAsync();
            });
            player.Completed += (_, _) => MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_player == player) _ = OnCompletedAsync(index);
            });

            _player = player;
            _index = index;
            player.Play();
            StartTimer();
            RaiseState();
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            StopPlayerOnly();
            _index = -1;
            RaiseState();
        }
        finally
        {
            _starting = false;
        }
    }

    private async Task OnCompletedAsync(int index)
    {
        if (index >= 0 && index < _queue.Count)
        {
            _queue[index].OnFinished?.Invoke();
        }

        if (_loopEnabled && index >= 0 && index < _queue.Count)
        {
            await StartIndexAsync(index);
            return;
        }

        if (index + 1 < _queue.Count)
        {
            await StartIndexAsync(index + 1);
            return;
        }

        StopPlayerOnly();
        _index = -1;
        RaiseState();
    }

    private static IVoicePlayer? CreatePlayer()
    {
#if ANDROID
        return new VoicePlayerAndroid();
#elif WINDOWS
        return new VoicePlayerWindows();
#else
        return null;
#endif
    }

    private void StartTimer()
    {
        _timer?.Stop();
        _timer = Application.Current?.Dispatcher.CreateTimer();
        if (_timer is null)
        {
            return;
        }

        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.Tick += (_, _) =>
        {
            if (_player is not null)
            {
                RaiseState();
            }
        };
        _timer.Start();
    }

    private void StopPlayerOnly()
    {
        _timer?.Stop();
        _timer = null;
        var player = _player;
        _player = null;
        if (player is not null)
        {
            try { player.Release(); } catch { }
        }
    }

    private void RaiseState()
    {
        var item = _index >= 0 && _index < _queue.Count ? _queue[_index] : null;
        var player = _player;
        State = new VoicePlaybackState(
            item?.Id,
            item?.Title,
            item?.Subtitle,
            player?.IsPlaying ?? false,
            player?.PositionSeconds ?? 0,
            player?.DurationSeconds ?? 0,
            _index >= 0 && _index + 1 < _queue.Count,
            _index > 0,
            _loopEnabled,
            VoicePlaybackSpeed.Label,
            _muted);

        MainThread.BeginInvokeOnMainThread(() => StateChanged?.Invoke(this, State));
    }
}
