using SkorpFiles.Spectacle.Core.Contracts;
using System.Diagnostics;
using System.Reflection;
using Windows.Storage;

namespace SkorpFiles.Spectacle.Core;

public sealed class PlayerService : IDisposable
{
    public IAudioPlaybackEngine Engine { get; }
    public ITrackMetadataReader Metadata { get; }

    public PlayerService(IAudioPlaybackEngine engine, ITrackMetadataReader metadata)
    {
        Engine = engine;
        Metadata = metadata;
    }

    public async Task<TrackInfo> OpenAsync(StorageFile file, CancellationToken ct = default)
    {
        // параллелим: теги и открытие
        var metaTask = Metadata.ReadAsync(file, ct);
        var openTask = Engine.OpenAsync(file, ct);

        await openTask;

        try
        {
            return await metaTask;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unreadable tags must not prevent the track from playing.
            Debug.WriteLine($"Failed to read tags: {ex}");
            return new TrackInfo { FileName = file.Name };
        }
    }

    public void Dispose() => Engine.Dispose();
}
