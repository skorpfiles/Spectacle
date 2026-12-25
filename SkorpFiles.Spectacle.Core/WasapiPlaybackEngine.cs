using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using SkorpFiles.Spectacle.Core.Contracts;
using SkorpFiles.Spectacle.Core.Playback;
using Windows.Storage;

namespace SkorpFiles.Spectacle.Core;

/// <summary>
/// Plays audio files through WASAPI, in shared or exclusive mode.
/// </summary>
/// <remarks>
/// All the work is done by one thread that executes queued commands, so the public members never block, and the events are
/// raised on that thread in the order in which things happen. The device is released whenever nothing is playing.
/// </remarks>
public sealed class WasapiPlaybackEngine : IAudioPlaybackEngine
{
    private static readonly TimeSpan PositionInterval = TimeSpan.FromMilliseconds(250);

    private const int ReconnectAttempts = 6;
    private const int ReconnectDelayMs = 200;

    private const int DeviceInvalidated = unchecked((int)0x88890004);
    private const int DeviceInUse = unchecked((int)0x8889000A);
    private const int AudioServiceNotRunning = unchecked((int)0x88890010);
    private const int ResourcesInvalidated = unchecked((int)0x88890026);
    private const int ElementNotFound = unchecked((int)0x80070490);

    private readonly string? _deviceId;
    private readonly BlockingCollection<Action> _commands = [];
    private readonly Thread _worker;

    // Used only by the worker thread.
    private readonly MMDeviceEnumerator _devices = new();
    private TrackSource? _source;
    private AudioOutput? _output;
    private MMDevice? _outputDevice;
    private long _outputStartedAt;
    private long _frame;

    // Written by the worker thread, read by any thread.
    private volatile PlaybackState _state = PlaybackState.Stopped;
    private long _positionTicks;
    private long _durationTicks;

    private double _volume = 1;
    private volatile bool _exclusiveMode;

    /// <param name="deviceId">The device to play to, or null to follow the default device of Windows.</param>
    public WasapiPlaybackEngine(string? deviceId = null)
    {
        _deviceId = deviceId;
        _worker = new Thread(Run) { IsBackground = true, Name = "Spectacle playback" };
        _worker.Start();
    }

    public event EventHandler<PlaybackState>? PlaybackStateChanged;
    public event EventHandler<TimeSpan>? PositionChanged;
    public event EventHandler<TimeSpan>? DurationChanged;
    public event EventHandler<string>? PlaybackFailed;
    public event EventHandler<string>? OutputChanged;

    public PlaybackState State => _state;

    public TimeSpan Position => new(Volatile.Read(ref _positionTicks));

    public TimeSpan Duration => new(Volatile.Read(ref _durationTicks));

    public double Volume
    {
        get => Volatile.Read(ref _volume);
        set
        {
            Volatile.Write(ref _volume, Math.Clamp(value, 0, 1));
            Post(() => _output?.SetGain((float)Volume));
        }
    }

    public bool ExclusiveMode
    {
        get => _exclusiveMode;
        set
        {
            if (_exclusiveMode == value)
                return;

            _exclusiveMode = value;
            Post(RestartOutput);
        }
    }

    /// <summary>
    /// Opens a file and stops the current track. If the file cannot be opened, the current track is not affected.
    /// </summary>
    public Task OpenAsync(StorageFile file, CancellationToken ct = default)
    {
        var path = file.Path;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var posted = Post(() =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                Open(path);
                completion.SetResult();
            }
            catch (OperationCanceledException)
            {
                completion.SetCanceled(ct);
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });

        return posted ? completion.Task : Task.FromException(new ObjectDisposedException(nameof(WasapiPlaybackEngine)));
    }

    public void Play() => Post(() =>
    {
        if (_source is null || _output is not null)
            return;

        StartOutput();
        SetState(PlaybackState.Playing);
    });

    public void Pause() => Post(() =>
    {
        if (_output is null)
            return;

        CloseOutput();
        ReportPosition();
        SetState(PlaybackState.Paused);
    });

    public void Stop() => Post(StopTrack);

    public void Seek(TimeSpan position) => Post(() =>
    {
        if (_source is null)
            return;

        _frame = Math.Clamp((long)(position.TotalSeconds * _source.SampleRate), 0, _source.LengthFrames);
        _output?.Seek(_frame);
        ReportPosition();
    });

    public void Dispose()
    {
        if (_commands.IsAddingCompleted)
            return;

        _commands.CompleteAdding();
        _worker.Join();
    }

    private bool Post(Action command)
    {
        try
        {
            _commands.Add(command);
            return true;
        }
        catch (InvalidOperationException)
        {
            // The engine has been disposed.
            return false;
        }
    }

    private void Run()
    {
        var notifications = _devices.CreateNotificationClient();
        notifications.DefaultDeviceChanged += (_, args) =>
        {
            if (args.Flow == DataFlow.Render && args.Role == Role.Multimedia && args.DeviceId is { } id)
                Post(() => OnDefaultDeviceChanged(id));
        };

        while (!_commands.IsCompleted)
        {
            try
            {
                if (_commands.TryTake(out var command, PositionInterval))
                    command();

                if (_output is not null)
                {
                    _frame = _output.Position;
                    ReportPosition();
                }
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        }

        CloseOutput();
        _source?.Dispose();

        // In this order: otherwise Windows keeps calling the released notification client, which crashes the process.
        notifications.Dispose();
        _devices.Dispose();
    }

    private void Open(string path)
    {
        var source = TrackSource.Open(path);

        StopTrack();
        _source?.Dispose();
        _source = source;

        var duration = TimeSpan.FromSeconds((double)source.LengthFrames / source.SampleRate);
        Volatile.Write(ref _durationTicks, duration.Ticks);
        DurationChanged?.Invoke(this, duration);
    }

    private void StartOutput()
    {
        if (_frame >= _source!.LengthFrames)
            _frame = 0;

        _outputDevice = _deviceId is null
            ? _devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
            : _devices.GetDevice(_deviceId);
        _output = AudioOutput.Create(_source, _frame, _outputDevice, _exclusiveMode, (float)Volume);
        _output.Stopped += (sender, error) => Post(() => OnOutputStopped((AudioOutput)sender!, error));
        _output.Play();
        _outputStartedAt = Environment.TickCount64;
        OutputChanged?.Invoke(this, _output.Description);
    }

    /// <summary>
    /// Releases the device and remembers the position.
    /// </summary>
    private void CloseOutput()
    {
        if (_output is not null)
        {
            _frame = _output.Position;
            _output.Dispose();
            _output = null;
            OutputChanged?.Invoke(this, string.Empty);
        }

        _outputDevice?.Dispose();
        _outputDevice = null;
    }

    private void RestartOutput()
    {
        if (_output is null)
            return;

        CloseOutput();
        StartOutput();
    }

    private void ReconnectOutput()
    {
        for (var attempt = 1; ; attempt++)
        {
            CloseOutput();
            try
            {
                StartOutput();
                return;
            }
            catch (COMException ex) when (attempt < ReconnectAttempts
                && ex.HResult is DeviceInvalidated or ResourcesInvalidated or ElementNotFound)
            {
                // Windows needs a moment to switch to another device or to apply new settings.
                Thread.Sleep(ReconnectDelayMs);
            }
        }
    }

    private void StopTrack()
    {
        CloseOutput();
        _frame = 0;
        ReportPosition();
        SetState(PlaybackState.Stopped);
    }

    private void OnDefaultDeviceChanged(string deviceId)
    {
        if (_deviceId is null && _output is not null && _output.DeviceId != deviceId)
            RestartOutput();
    }

    private void OnOutputStopped(AudioOutput output, Exception? error)
    {
        if (output != _output)
            return; // already replaced

        if (error is null)
        {
            // The user may have moved back from the end in the meantime.
            if (output.HasEnded)
                StopTrack();
        }
        else if (error.HResult is DeviceInvalidated or ResourcesInvalidated && Environment.TickCount64 - _outputStartedAt > 1000)
        {
            // The device was unplugged or its settings were changed. Continue on whatever is the default device now.
            ReconnectOutput();
        }
        else
        {
            Fail(error);
        }
    }

    private void Fail(Exception error)
    {
        CloseOutput();
        SetState(PlaybackState.Failed);
        PlaybackFailed?.Invoke(this, error.HResult switch
        {
            DeviceInUse => "another app is using the audio device exclusively.",
            ElementNotFound => "no audio output device was found.",
            DeviceInvalidated or ResourcesInvalidated => "the audio output device is no longer available.",
            AudioServiceNotRunning => "the Windows audio service is not running.",
            _ => error.Message.Trim()
        });
    }

    private void ReportPosition()
    {
        var position = _source is null ? TimeSpan.Zero : TimeSpan.FromSeconds((double)_frame / _source.SampleRate);
        Volatile.Write(ref _positionTicks, position.Ticks);
        PositionChanged?.Invoke(this, position);
    }

    private void SetState(PlaybackState state)
    {
        if (_state == state)
            return;

        _state = state;
        PlaybackStateChanged?.Invoke(this, state);
    }
}
