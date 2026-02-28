using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using SkorpFiles.Spectacle.Core.Contracts;

namespace SkorpFiles.Spectacle.Core;

public sealed class AudioPlaybackEngine : IAudioPlaybackEngine
{
    private readonly MediaPlayer _player;

    private MediaPlaybackList? _list;

    private readonly object _gate = new();
    private PlaybackState _state = PlaybackState.Stopped;
    private TimeSpan _duration = TimeSpan.Zero;

    private CancellationTokenSource _positionLoopCts = new();
    private Task _positionLoopTask = Task.CompletedTask;

    public event EventHandler<PlaybackState>? PlaybackStateChanged;
    public event EventHandler<TimeSpan>? PositionChanged;
    public event EventHandler<TimeSpan>? DurationChanged;

    public PlaybackState State { get { lock (_gate) return _state; } }

    public TimeSpan Position => _player.PlaybackSession.Position;

    public TimeSpan Duration { get { lock (_gate) return _duration; } }

    public double Volume
    {
        get => _player.Volume;
        set => _player.Volume = Math.Clamp(value, 0, 1);
    }

    public AudioPlaybackEngine()
    {
        _player = new MediaPlayer { AutoPlay = false };

        var session = _player.PlaybackSession;
        session.PlaybackStateChanged += OnPlaybackStateChanged;
        session.NaturalDurationChanged += OnNaturalDurationChanged;

        _player.MediaFailed += (_, __) =>
        {
            // Ошибка декодирования/источника
            Stop();
        };

        StartPositionLoop();
    }

    /// <summary>
    /// Интерфейсный метод: открывает один файл.
    /// Внутри всё равно используем MediaPlaybackList (база для gapless).
    /// </summary>
    public Task OpenAsync(StorageFile file, CancellationToken ct = default)
        => SetQueueAsync(new[] { file }, startIndex: 0, ct);

    /// <summary>
    /// Доп. метод: задать очередь треков (gapless между ними).
    /// </summary>
    public Task SetQueueAsync(IEnumerable<StorageFile> files, int startIndex = 0, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var listFiles = files?.ToList() ?? new List<StorageFile>();
        if (listFiles.Count == 0)
            throw new ArgumentException("Queue is empty.", nameof(files));

        if (startIndex < 0 || startIndex >= listFiles.Count)
            throw new ArgumentOutOfRangeException(nameof(startIndex));

        Stop();

        var newList = new MediaPlaybackList();

        foreach (var f in listFiles)
        {
            ct.ThrowIfCancellationRequested();
            var source = MediaSource.CreateFromStorageFile(f);
            newList.Items.Add(new MediaPlaybackItem(source));
        }

        AttachPlaybackList(newList);

        _list = newList;
        _list.StartingItem = _list.Items[startIndex];

        _player.Source = _list;

        lock (_gate) _duration = TimeSpan.Zero;
        RaiseDurationChanged(TimeSpan.Zero);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Доп. метод: добавить трек в конец очереди.
    /// </summary>
    public Task EnqueueAsync(StorageFile file, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (_list is null)
            return SetQueueAsync(new[] { file }, 0, ct);

        var source = MediaSource.CreateFromStorageFile(file);
        _list.Items.Add(new MediaPlaybackItem(source));
        return Task.CompletedTask;
    }

    public void Play()
    {
        _player.Play();
        // состояние обновится из PlaybackStateChanged
    }

    public void Pause()
    {
        _player.Pause();
    }

    public void Stop()
    {
        _player.Pause();
        _player.PlaybackSession.Position = TimeSpan.Zero;
        SetState(PlaybackState.Stopped);

        // Чтобы UI сразу получил сброс позиции (часто ожидаемо)
        RaisePositionChanged(TimeSpan.Zero);
    }

    public void Seek(TimeSpan position)
    {
        if (Duration == TimeSpan.Zero)
            return;

        _player.PlaybackSession.Position = position;
        RaisePositionChanged(Position);
    }

    private void AttachPlaybackList(MediaPlaybackList list)
    {
        if (_list is not null)
        {
            _list.CurrentItemChanged -= OnCurrentItemChanged;
            _list.ItemFailed -= OnItemFailed;
        }

        list.CurrentItemChanged += OnCurrentItemChanged;
        list.ItemFailed += OnItemFailed;
    }

    private void OnCurrentItemChanged(MediaPlaybackList sender, CurrentMediaPlaybackItemChangedEventArgs args)
    {
        // На смене трека сбрасываем duration и позицию — UI не должен видеть прошлые значения
        lock (_gate) _duration = TimeSpan.Zero;
        RaiseDurationChanged(TimeSpan.Zero);
        RaisePositionChanged(TimeSpan.Zero);
    }

    private void OnItemFailed(MediaPlaybackList sender, MediaPlaybackItemFailedEventArgs args)
    {
        Stop();
    }

    private void OnPlaybackStateChanged(MediaPlaybackSession sender, object args)
    {
        var newState = sender.PlaybackState switch
        {
            MediaPlaybackState.Playing => PlaybackState.Playing,
            MediaPlaybackState.Paused => PlaybackState.Paused,
            _ => PlaybackState.Stopped
        };

        SetState(newState);
    }

    private void OnNaturalDurationChanged(MediaPlaybackSession sender, object args)
    {
        var d = sender.NaturalDuration;
        lock (_gate) _duration = d;
        RaiseDurationChanged(d);
    }

    private void SetState(PlaybackState newState)
    {
        bool changed;
        lock (_gate)
        {
            changed = _state != newState;
            _state = newState;
        }

        if (changed)
            PlaybackStateChanged?.Invoke(this, newState);
    }

    private void StartPositionLoop()
    {
        _positionLoopTask = Task.Run(async () =>
        {
            // PeriodicTimer доступен в .NET 6+
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            var ct = _positionLoopCts.Token;

            try
            {
                while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    // Не спамим позицию, когда не играем
                    if (State == PlaybackState.Playing)
                        RaisePositionChanged(Position);
                }
            }
            catch (OperationCanceledException)
            {
                // normal on dispose
            }
        });
    }

    private void RaisePositionChanged(TimeSpan position)
        => PositionChanged?.Invoke(this, position);

    private void RaiseDurationChanged(TimeSpan duration)
        => DurationChanged?.Invoke(this, duration);

    public void Dispose()
    {
        if (_list is not null)
        {
            _list.CurrentItemChanged -= OnCurrentItemChanged;
            _list.ItemFailed -= OnItemFailed;
        }

        _positionLoopCts.Cancel();
        try { _positionLoopTask.Wait(TimeSpan.FromSeconds(1)); } catch { /* ignore */ }
        _positionLoopCts.Dispose();

        _player.Dispose();
    }
}