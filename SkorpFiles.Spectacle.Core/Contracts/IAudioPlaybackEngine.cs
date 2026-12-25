using Windows.Storage;

namespace SkorpFiles.Spectacle.Core.Contracts;

public interface IAudioPlaybackEngine : IDisposable
{
    event EventHandler<PlaybackState>? PlaybackStateChanged;
    event EventHandler<TimeSpan>? PositionChanged;
    event EventHandler<TimeSpan>? DurationChanged;

    /// <summary>
    /// Raised when a track cannot be opened or stops because of an error. The argument is a message for the user.
    /// </summary>
    event EventHandler<string>? PlaybackFailed;

    /// <summary>
    /// Raised with the sample rate that the device receives, in Hz, when playback starts or moves to another device or mode.
    /// </summary>
    event EventHandler<int>? OutputSampleRateChanged;

    PlaybackState State { get; }
    TimeSpan Position { get; }
    TimeSpan Duration { get; }
    double Volume { get; set; } // 0..1

    /// <summary>
    /// Whether to play directly to the device, without mixing and resampling by Windows. Other apps are silent meanwhile.
    /// If the device does not support it for the current track, shared mode is used.
    /// </summary>
    bool ExclusiveMode { get; set; }

    Task OpenAsync(StorageFile file, CancellationToken ct = default);

    void Play();
    void Pause();
    void Stop();
    void Seek(TimeSpan position);
}
