namespace SkorpFiles.Spectacle.Core.Contracts;

public sealed class TrackInfo
{
    public required string FileName { get; init; }
    public string? Artist { get; init; }
    public string? Title { get; init; }
    public string? Album { get; init; }
    public uint? Year { get; init; }
    public int? BitrateKbps { get; init; }
    public double? SampleRateKHz { get; init; }
    public int? BitsPerSample { get; init; }

    // Обложка как bytes (UI сам решает, как превратить в BitmapImage)
    public byte[]? CoverBytes { get; init; }
}
