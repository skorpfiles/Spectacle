using System.Buffers.Binary;
using NAudio.MediaFoundation;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SkorpFiles.Spectacle.Core.Playback;

/// <summary>
/// The last stage before the device: adapts channels and sample rate, applies the volume and converts the samples to the
/// device's format. At full volume and an unchanged sample rate, lossless audio passes through bit for bit.
/// </summary>
/// <remarks>
/// After the end of the track the stream continues with silence, because in exclusive mode the device accepts only full
/// buffers. <see cref="Ended"/> tells when the track itself has been played.
/// </remarks>
internal sealed class OutputStream : IWaveProvider, IDisposable
{
    private const double VolumeRampSeconds = 0.02;

    // The silence after the track. It must be longer than two device buffers for the end of the track to be heard.
    private const double TailSeconds = 0.25;

    private readonly ReadAheadBuffer _input;
    private readonly MediaFoundationResampler? _resampler;
    private readonly ISampleProvider _samples;
    private readonly WaveFormatExtensible _format;
    private readonly float _gainStep;

    private readonly object _gate = new();
    private float[] _buffer = [];
    private float _gain;
    private float _targetGain;
    private long _startFrame;
    private long _framesSinceSeek;
    private long _trackFramesSinceSeek;
    private long _framesTotal;
    private bool _endOfTrack;
    private uint _random = 0x9E3779B9;

    public OutputStream(ReadAheadBuffer input, WaveFormatExtensible format, float gain, long startFrame)
    {
        _input = input;
        _format = format;
        _startFrame = startFrame;
        _targetGain = gain;
        _gain = startFrame == 0 ? gain : 0; // resuming in the middle of a track fades in, to avoid a click
        _gainStep = (float)(1 / (VolumeRampSeconds * format.SampleRate));

        ISampleProvider samples = input.WaveFormat.Channels == 1 && format.Channels == 2
            ? new MonoToStereoSampleProvider(input)
            : input;

        if (samples.WaveFormat.SampleRate != format.SampleRate)
        {
            _resampler = new MediaFoundationResampler(samples.ToWaveProvider(),
                WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels))
            {
                ResamplerQuality = 60 // the maximum
            };
            samples = _resampler.ToSampleProvider();
        }

        _samples = samples;
    }

    /// <summary>
    /// Raised on the audio thread when the track and the silence after it have been read.
    /// </summary>
    public event EventHandler? Ended;

    public bool HasEnded
    {
        get { lock (_gate) return IsTailComplete(); }
    }

    public WaveFormat WaveFormat => _format;

    public void SetGain(float gain)
    {
        lock (_gate)
            _targetGain = gain;
    }

    public void Seek(long frame)
        => _input.Seek(frame, flush =>
        {
            lock (_gate)
            {
                flush();
                _resampler?.Reposition();
                _startFrame = frame;
                _framesSinceSeek = 0;
                _trackFramesSinceSeek = 0;
                _endOfTrack = false;
                _gain = 0;
            }
        });

    /// <summary>
    /// Returns the track position that is being heard, in the track's own frames.
    /// </summary>
    /// <param name="playedFrames">The number of frames the device has played since it was started.</param>
    public long GetPosition(long playedFrames)
    {
        lock (_gate)
        {
            var queued = Math.Max(0, _framesTotal - playedFrames);
            var heard = Math.Clamp(_framesSinceSeek - queued, 0, _trackFramesSinceSeek);
            var heardInTrack = heard * _input.WaveFormat.SampleRate / _format.SampleRate - _input.SilentFrames;
            return _startFrame + Math.Max(0, heardInTrack);
        }
    }

    public int Read(Span<byte> destination)
    {
        var frames = destination.Length / _format.BlockAlign;
        bool justEnded;

        lock (_gate)
        {
            var sampleCount = frames * _format.Channels;
            if (_buffer.Length < sampleCount)
                _buffer = new float[sampleCount];

            var read = 0;
            while (read < sampleCount && !_endOfTrack)
            {
                var count = _samples.Read(_buffer.AsSpan(read, sampleCount - read));
                _endOfTrack = count == 0;
                read += count;
            }

            var samples = _buffer.AsSpan(0, sampleCount);
            samples[read..].Clear();
            ApplyGain(samples);
            Convert(samples, destination);

            var hadEnded = IsTailComplete();
            _framesSinceSeek += frames;
            _trackFramesSinceSeek += read / _format.Channels;
            _framesTotal += frames;
            justEnded = !hadEnded && IsTailComplete();
        }

        if (justEnded)
            Ended?.Invoke(this, EventArgs.Empty);

        return frames * _format.BlockAlign;
    }

    public void Dispose() => _resampler?.Dispose();

    private bool IsTailComplete()
        => _endOfTrack && _framesSinceSeek - _trackFramesSinceSeek >= TailSeconds * _format.SampleRate;

    private void ApplyGain(Span<float> samples)
    {
        var channels = _format.Channels;
        var i = 0;

        for (; _gain != _targetGain && i < samples.Length; i += channels)
        {
            _gain = _gain < _targetGain
                ? Math.Min(_gain + _gainStep, _targetGain)
                : Math.Max(_gain - _gainStep, _targetGain);
            for (var c = 0; c < channels; c++)
                samples[i + c] *= _gain;
        }

        if (_gain == 1)
            return;

        for (; i < samples.Length; i++)
            samples[i] *= _gain;
    }

    private void Convert(ReadOnlySpan<float> samples, Span<byte> destination)
    {
        if (_format.SubFormat == AudioSubtypes.MFAudioFormat_Float)
        {
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples).CopyTo(destination);
            return;
        }

        switch (_format.BitsPerSample)
        {
            case 16:
                for (var i = 0; i < samples.Length; i++)
                    BinaryPrimitives.WriteInt16LittleEndian(destination[(i * 2)..], (short)ToInt16(samples[i]));
                break;

            case 24:
                for (var i = 0; i < samples.Length; i++)
                {
                    var value = ToInt(samples[i], 24);
                    destination[i * 3] = (byte)value;
                    destination[i * 3 + 1] = (byte)(value >> 8);
                    destination[i * 3 + 2] = (byte)(value >> 16);
                }
                break;

            case 32:
                // The valid bits are the upper ones.
                var validBits = _format.ValidBitsPerSample;
                for (var i = 0; i < samples.Length; i++)
                    BinaryPrimitives.WriteInt32LittleEndian(destination[(i * 4)..], ToInt(samples[i], validBits) << (32 - validBits));
                break;

            default:
                throw new NotSupportedException($"Unsupported output format: {_format}.");
        }
    }

    private static int ToInt(float sample, int bits)
    {
        var scale = (double)(1L << (bits - 1));
        return (int)Math.Clamp(Math.Round(sample * scale), -scale, scale - 1);
    }

    private int ToInt16(float sample)
    {
        var scaled = sample * 32768.0;

        // Samples that fit 16 bits exactly stay untouched. The others are dithered, so that rounding adds faint noise
        // instead of distortion.
        if (scaled != Math.Round(scaled))
            scaled += NextRandom() - NextRandom();

        return (int)Math.Clamp(Math.Round(scaled), short.MinValue, short.MaxValue);
    }

    // Xorshift: uniform in [0, 1).
    private double NextRandom()
    {
        _random ^= _random << 13;
        _random ^= _random >> 17;
        _random ^= _random << 5;
        return _random / 4294967296.0;
    }
}
