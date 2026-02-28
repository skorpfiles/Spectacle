using SkorpFiles.Spectacle.Core.Contracts;
using Windows.Storage;

namespace SkorpFiles.Spectacle.Core;

public sealed class TagLibMetadataReader : ITrackMetadataReader
{
    public async Task<TrackInfo> ReadAsync(StorageFile file, CancellationToken ct = default)
    {
        // TagLib# работает по пути (desktop-режим)
        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();

            using var tagFile = TagLib.File.Create(file.Path);

            var pic = tagFile.Tag.Pictures?.FirstOrDefault();
            byte[]? cover = null;
            if (pic?.Data is { } data && data.Count > 0)
                cover = data.Data;

            return new TrackInfo
            {
                FileName = file.Name,
                Artist = string.Join('/', tagFile.Tag.Performers),
                Title = tagFile.Tag.Title ?? Path.GetFileNameWithoutExtension(file.Name),
                Album = tagFile.Tag.Album,
                Year = tagFile.Tag.Year > 0 ? tagFile.Tag.Year : null,
                CoverBytes = cover
            };
        }, ct);
    }
}