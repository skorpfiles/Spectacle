using NAudio.MediaFoundation;
using NAudio.Wave;
using NLayer;

namespace SkorpFiles.Spectacle.Core.Playback;

/// <summary>
/// A decoded track: interleaved 32-bit float samples at the file's own sample rate, with sample-accurate seeking.
/// Not thread-safe.
/// </summary>
internal abstract class TrackSource : IDisposable
{
    public abstract int SampleRate { get; }

    public abstract int Channels { get; }

    /// <summary>Track length in frames (one frame is one sample for each channel).</summary>
    public abstract long LengthFrames { get; }

    /// <summary>Reads whole frames. Returns the number of samples read, 0 at the end of the track.</summary>
    public abstract int Read(Span<float> buffer);

    public abstract void Seek(long frame);

    public abstract void Dispose();

    public static TrackSource Open(string path)
    {
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".aiff" or ".aif":
                // Media Foundation has no AIFF reader.
                return OpenAiff(path);

            case ".mp3":
                // The Media Foundation MP3 decoder rounds to 16 bits and clips peaks above full scale, even when asked
                // for float output. NLayer does neither.
                if (Mp3Source.TryOpen(path) is { } mp3)
                    return mp3;
                break;
        }

        try
        {
            return new WaveStreamSource(new MediaFoundationReader(path, new() { RequestFloatOutput = true }));
        }
        catch (MediaFoundationException ex)
        {
            throw new NotSupportedException("The file is damaged or its format is not supported.", ex);
        }
    }

    private static WaveStreamSource OpenAiff(string path)
    {
        // AiffFileReader closes only the files that it opened itself, and not even those if they are invalid.
        var file = File.OpenRead(path);
        try
        {
            return new WaveStreamSource(new AiffFileReader(file), file);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private sealed class Mp3Source : TrackSource
    {
        private readonly FileStream _file;
        private readonly MpegFile _mpeg;

        private Mp3Source(FileStream file, MpegFile mpeg)
        {
            _file = file;
            _mpeg = mpeg;
            SampleRate = mpeg.SampleRate;
            Channels = mpeg.Channels;
            LengthFrames = mpeg.Length / (sizeof(float) * Channels);
        }

        public override int SampleRate { get; }
        public override int Channels { get; }
        public override long LengthFrames { get; }

        public static Mp3Source? TryOpen(string path)
        {
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1 << 16);
            try
            {
                var source = new Mp3Source(file, new MpegFile(file));
                if (source.LengthFrames > 0)
                    return source;
            }
            catch (Exception)
            {
                // Not something NLayer understands. Let Media Foundation try.
            }

            file.Dispose();
            return null;
        }

        public override int Read(Span<float> buffer) => _mpeg.ReadSamples(buffer);

        public override void Seek(long frame) => _mpeg.Position = frame * Channels * sizeof(float);

        public override void Dispose()
        {
            _mpeg.Dispose();
            _file.Dispose();
        }
    }

    private sealed class WaveStreamSource(WaveStream stream, IDisposable? file = null) : TrackSource
    {
        // Lossy decoders need some preceding audio to produce correct output, so decoding resumes a little earlier than
        // the requested position and the extra part is thrown away.
        private const int PrerollFrames = 4096;

        private readonly ISampleProvider _samples = stream.ToSampleProvider();

        public override int SampleRate => stream.WaveFormat.SampleRate;
        public override int Channels => stream.WaveFormat.Channels;
        public override long LengthFrames => stream.Length / stream.WaveFormat.BlockAlign;

        public override int Read(Span<float> buffer) => _samples.Read(buffer);

        public override void Seek(long frame)
        {
            var start = Math.Max(0, frame - PrerollFrames);
            stream.Position = start * stream.WaveFormat.BlockAlign;

            var toSkip = (int)(frame - start) * Channels;
            var skipped = new float[toSkip];
            while (toSkip > 0)
            {
                var read = _samples.Read(skipped.AsSpan(0, toSkip));
                if (read == 0)
                    break;
                toSkip -= read;
            }
        }

        public override void Dispose()
        {
            stream.Dispose();
            file?.Dispose();
        }
    }
}
