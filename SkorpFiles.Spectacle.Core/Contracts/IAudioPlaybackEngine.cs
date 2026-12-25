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

    PlaybackState State { get; }
    TimeSpan Position { get; }
    TimeSpan Duration { get; }
    double Volume { get; set; } // 0..1

    Task OpenAsync(StorageFile file, CancellationToken ct = default);

    void Play();
    void Pause();
    void Stop();
    void Seek(TimeSpan position);
}
