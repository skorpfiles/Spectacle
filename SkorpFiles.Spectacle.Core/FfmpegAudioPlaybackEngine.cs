using FFmpegInteropX;
using SkorpFiles.Spectacle.Core.Contracts;
using Windows.Media.Playback;
using Windows.Storage;

namespace SkorpFiles.Spectacle.Core;
public sealed class FfmpegAudioPlaybackEngine : IAudioPlaybackEngine
{
    private readonly MediaPlayer _player;
    private FFmpegMediaSource? _ffmpegSource;

    private PlaybackState _state = PlaybackState.None;

    private readonly Timer _posTimer;
    private TimeSpan _lastDuration = TimeSpan.Zero;
    private TimeSpan _lastPosition = TimeSpan.Zero;

    public event EventHandler<PlaybackState>? PlaybackStateChanged;
    public event EventHandler<TimeSpan>? PositionChanged;
    public event EventHandler<TimeSpan>? DurationChanged;

    public PlaybackState State => _state;
    public TimeSpan Position => _player.PlaybackSession.Position;
    public TimeSpan Duration => _player.PlaybackSession.NaturalDuration;

    public double Volume
    {
        get => _player.Volume;
        set => _player.Volume = Math.Clamp(value, 0.0, 1.0);
    }

    public FfmpegAudioPlaybackEngine()
    {
        _player = new MediaPlayer
        {
            AutoPlay = false,
        };

        // События MediaPlayer
        _player.MediaOpened += (_, __) =>
        {
            PublishDurationIfChanged(force: true);
            SetState(MapPlaybackState(_player.PlaybackSession.PlaybackState));
        };

        _player.MediaEnded += (_, __) =>
        {
            // Ended не всегда приходит как отдельный PlaybackState, поэтому фиксируем явно
            SetState(PlaybackState.Ended);
        };

        _player.MediaFailed += (_, __) =>
        {
            SetState(PlaybackState.Failed);
        };

        _player.PlaybackSession.PlaybackStateChanged += (_, __) =>
        {
            // PlaybackStateChanged может прилетать часто — но SetState сам отфильтрует
            SetState(MapPlaybackState(_player.PlaybackSession.PlaybackState));
        };

        // Троттлим обновление позиции (чтобы не спамить UI)
        _posTimer = new Timer(_ =>
        {
            if (_player.Source is null) return;

            var pos = _player.PlaybackSession.Position;
            if (pos != _lastPosition)
            {
                _lastPosition = pos;
                PositionChanged?.Invoke(this, pos);
            }

            PublishDurationIfChanged(force: false);
        }, null, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250));
    }

    public async Task OpenAsync(StorageFile file, CancellationToken ct = default)
    {
        if (file is null) throw new ArgumentNullException(nameof(file));

        SetState(PlaybackState.Opening);

        // Сбрасываем старое
        _player.Pause();
        _player.Source = null;

        _ffmpegSource?.Dispose();
        _ffmpegSource = null;

        _lastDuration = TimeSpan.Zero;
        _lastPosition = TimeSpan.Zero;

        try
        {
            // Важно: stream открываем из StorageFile
            using var stream = await file.OpenReadAsync();
            ct.ThrowIfCancellationRequested();

            // pre50: CreateFromStreamAsync(stream) без конфига
            _ffmpegSource = await FFmpegMediaSource.CreateFromStreamAsync(stream);

            // Для корректного пайплайна WinUI/MediaPlayer лучше MediaPlaybackItem
            var playbackItem = _ffmpegSource.CreateMediaPlaybackItem();

            _player.Source = playbackItem;

            // Сброс позиции
            _player.PlaybackSession.Position = TimeSpan.Zero;
            PositionChanged?.Invoke(this, TimeSpan.Zero);

            // Натуральная длительность станет доступна после MediaOpened, но попробуем опубликовать
            PublishDurationIfChanged(force: false);

            SetState(PlaybackState.Stopped);
        }
        catch
        {
            SetState(PlaybackState.Failed);
            throw;
        }
    }

    public void Play()
    {
        if (_player.Source is null) return;
        _player.Play();
        // PlaybackStateChanged прилетит сам, но можно ускорить UI
        SetState(PlaybackState.Playing);
    }

    public void Pause()
    {
        if (_player.Source is null) return;
        _player.Pause();
        SetState(PlaybackState.Paused);
    }

    public void Stop()
    {
        if (_player.Source is null) return;

        _player.Pause();
        _player.PlaybackSession.Position = TimeSpan.Zero;

        _lastPosition = TimeSpan.Zero;
        PositionChanged?.Invoke(this, TimeSpan.Zero);

        SetState(PlaybackState.Stopped);
    }

    public void Seek(TimeSpan position)
    {
        if (_player.Source is null) return;

        var dur = _player.PlaybackSession.NaturalDuration;

        // clamp если duration известна
        if (dur > TimeSpan.Zero && dur != TimeSpan.MaxValue)
        {
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;
            if (position > dur) position = dur;
        }
        else
        {
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        }

        _player.PlaybackSession.Position = position;

        _lastPosition = position;
        PositionChanged?.Invoke(this, position);
    }

    private void PublishDurationIfChanged(bool force)
    {
        var dur = _player.PlaybackSession.NaturalDuration;

        // Иногда dur == 0 или MaxValue, пока не открылось
        if (dur <= TimeSpan.Zero || dur == TimeSpan.MaxValue)
            return;

        if (force || dur != _lastDuration)
        {
            _lastDuration = dur;
            DurationChanged?.Invoke(this, dur);
        }
    }

    private static PlaybackState MapPlaybackState(MediaPlaybackState st) => st switch
    {
        MediaPlaybackState.None => PlaybackState.None,
        MediaPlaybackState.Opening => PlaybackState.Opening,
        MediaPlaybackState.Buffering => PlaybackState.Opening,
        MediaPlaybackState.Playing => PlaybackState.Playing,
        MediaPlaybackState.Paused => PlaybackState.Paused,
        _ => PlaybackState.Stopped
    };

    private void SetState(PlaybackState state)
    {
        if (_state == state) return;
        _state = state;
        PlaybackStateChanged?.Invoke(this, state);
    }

    public void Dispose()
    {
        _posTimer.Dispose();

        try { _player.Pause(); } catch { /* ignore */ }

        _player.Source = null;

        _ffmpegSource?.Dispose();
        _ffmpegSource = null;

        _player.Dispose();
    }
}