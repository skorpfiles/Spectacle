using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using SkorpFiles.Spectacle.Core.Contracts;

namespace SkorpFiles.Spectacle.Core;

public sealed class AudioPlaybackEngine : IAudioPlaybackEngine
{
    private readonly MediaPlayer _player;

    private MediaPlaybackList? _list;

    private readonly Lock _gate = new();

    private readonly CancellationTokenSource _positionLoopCts = new();
    private Task _positionLoopTask = Task.CompletedTask;

    public event EventHandler<PlaybackState>? PlaybackStateChanged;
    public event EventHandler<TimeSpan>? PositionChanged;
    public event EventHandler<TimeSpan>? DurationChanged;
    public event EventHandler<string>? PlaybackFailed;

    public PlaybackState State { get; set; } = PlaybackState.Stopped;

    public TimeSpan Position => _player.PlaybackSession.Position;

    public TimeSpan Duration { get; set; } = TimeSpan.Zero;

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

        _player.MediaFailed += (_, args) => Fail(args.ExtendedErrorCode);

        StartPositionLoop();
    }

    /// <summary>
    /// Asynchronously opens the specified storage file and prepares it for audio playback.
    /// </summary>
    /// <remarks>This method initiates the opening of the file and may throw exceptions if the file cannot be
    /// accessed or opened.</remarks>
    /// <param name="file">The storage file to be opened. This parameter cannot be null.</param>
    /// <param name="ct">A cancellation token that can be used to cancel the operation. The default value is a token that cannot be
    /// canceled.</param>
    /// <returns>A task that represents the asynchronous operation of opening the file for playback.</returns>
    public Task OpenAsync(StorageFile file, CancellationToken ct = default)
        => SetQueueAsync([file], startIndex: 0, ct);

    /// <summary>
    /// Sets the playback queue with the provided collection of storage files, starting from the specified index.
    /// </summary>
    /// <param name="files">Collection of files.</param>
    /// <param name="startIndex">Index of the start item</param>
    /// <param name="ct">A cancellation token that can be used to cancel the operation.</param>
    /// <returns></returns>
    /// <exception cref="ArgumentException"></exception>
    /// <exception cref="ArgumentOutOfRangeException"></exception>
    public Task SetQueueAsync(IEnumerable<StorageFile> files, int startIndex = 0, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var listFiles = files?.ToList() ?? [];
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

        var oldList = _list;
        _list = newList;
        _list.StartingItem = _list.Items[startIndex];

        _player.Source = _list;
        DisposeSources(oldList);

        lock (_gate)
        {
            Duration = TimeSpan.Zero;
        }
        RaiseDurationChanged(TimeSpan.Zero);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Adds a single file to the end of the current playback queue. If the queue is not yet initialized, it creates a new queue with the provided file as the first item.
    /// </summary>
    /// <param name="file">A file to add.</param>
    /// <param name="ct">A cancellation token that can be used to cancel the operation.</param>
    /// <returns></returns>
    public Task EnqueueAsync(StorageFile file, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (_list is null)
            return SetQueueAsync([file], 0, ct);

        var source = MediaSource.CreateFromStorageFile(file);
        _list.Items.Add(new MediaPlaybackItem(source));
        return Task.CompletedTask;
    }

    public void Play()
    {
        _player.Play();
        // status will be refreshed from PlaybackStateChanged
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

        // To reset position and duration immediately, as the MediaPlayer may take some time to update them after stopping, and it's often expected for the UI to reflect the reset position right away.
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
        lock (_gate)
            Duration = TimeSpan.Zero;
        RaiseDurationChanged(TimeSpan.Zero);
        RaisePositionChanged(TimeSpan.Zero);
    }

    private void OnItemFailed(MediaPlaybackList sender, MediaPlaybackItemFailedEventArgs args)
        => Fail(args.Error.ExtendedError);

    private void Fail(Exception? error)
    {
        Stop();
        PlaybackFailed?.Invoke(this, string.IsNullOrWhiteSpace(error?.Message)
            ? "Windows cannot play this file."
            : error.Message.Trim());
    }

    private static void DisposeSources(MediaPlaybackList? list)
    {
        if (list is null)
            return;

        foreach (var item in list.Items)
            item.Source.Dispose();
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
        lock (_gate)
            Duration = d;
        RaiseDurationChanged(d);
    }

    private void SetState(PlaybackState newState)
    {
        bool changed;
        lock (_gate)
        {
            changed = State != newState;
            State = newState;
        }

        if (changed)
            PlaybackStateChanged?.Invoke(this, newState);
    }

    private void StartPositionLoop()
    {
        _positionLoopTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            var ct = _positionLoopCts.Token;

            try
            {
                while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    // Don't raise position changed if not playing, to avoid unnecessary UI updates and potential performance issues. Position will be updated when playback starts or when seeking.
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
        try 
        {
            _positionLoopTask.Wait(TimeSpan.FromSeconds(1)); 
        } 
        catch 
        {
            /* ignore */ 
        }
        _positionLoopCts.Dispose();

        _player.Dispose();
        DisposeSources(_list);
    }
}