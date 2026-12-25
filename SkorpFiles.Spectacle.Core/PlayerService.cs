using SkorpFiles.Spectacle.Core.Contracts;
using System.Diagnostics;
using System.Reflection;
using Windows.Storage;

namespace SkorpFiles.Spectacle.Core;

public sealed class PlayerService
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

        await Task.WhenAll(metaTask, openTask);
        return await metaTask;
    }
}
