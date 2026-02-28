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
        Debug.WriteLine("BaseDirectory = " + AppContext.BaseDirectory);
        var dotnetPath = Path.Combine(AppContext.BaseDirectory, "FFmpegInteropX.DotNet.dll");
        Debug.WriteLine("DotNet exists = " + File.Exists(dotnetPath));

        if (File.Exists(dotnetPath))
        {
            var an = AssemblyName.GetAssemblyName(dotnetPath);
            Debug.WriteLine($"DotNet AssemblyName = {an.FullName}");
        }

        // параллелим: теги и открытие
        var metaTask = Metadata.ReadAsync(file, ct);
        var openTask = Engine.OpenAsync(file, ct);

        await Task.WhenAll(metaTask, openTask);
        return await metaTask;
    }
}
