using Windows.Storage;

namespace SkorpFiles.Spectacle.Core.Contracts;

public interface ITrackMetadataReader
{
    Task<TrackInfo> ReadAsync(StorageFile file, CancellationToken ct = default);
}
