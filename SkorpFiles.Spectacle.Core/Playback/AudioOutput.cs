using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace SkorpFiles.Spectacle.Core.Playback;

/// <summary>
/// Plays one track to one device from a given position until it is disposed or the track ends. The device is held only
/// while this object exists.
/// </summary>
internal sealed class AudioOutput : IDisposable
{
    // Short enough for the volume and seeking to feel immediate, long enough to survive a busy system.
    private const int LatencyMs = 100;

    private readonly ReadAheadBuffer _input;
    private readonly OutputStream _stream;
    private readonly WasapiPlayer _player;
    private long _position;

    private AudioOutput(TrackSource source, long startFrame, MMDevice device, WaveFormatExtensible format, bool exclusive, float gain)
    {
        DeviceId = device.ID;
        Description = Describe(source.SampleRate, format, exclusive);
        _position = startFrame;

        var builder = new WasapiPlayerBuilder()
            .WithDevice(device)
            .WithEventSync()
            .WithLatency(LatencyMs)
            .WithCategory(AudioStreamCategory.Media)
            .WithMmcssThreadPriority("Pro Audio");

        _input = new ReadAheadBuffer(source);
        _stream = new OutputStream(_input, format, gain, startFrame);
        _player = (exclusive ? builder.WithExclusiveMode() : builder.WithSharedMode()).Build();
        try
        {
            _stream.Ended += (_, _) => Stopped?.Invoke(this, null);
            _player.PlaybackStopped += (_, args) =>
            {
                if (args.Exception is not null)
                    Stopped?.Invoke(this, args.Exception);
            };
            _player.Init(_stream);
            _input.Start(startFrame);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Raised when the track has been played to the end, or with an exception when playback fails. Not raised on the
    /// thread that created the output.
    /// </summary>
    public event EventHandler<Exception?>? Stopped;

    /// <summary>Whether the track has been played to the end. Seeking back resets it.</summary>
    public bool HasEnded => _stream.HasEnded;

    public string DeviceId { get; }

    public string Description { get; }

    /// <summary>The track position being heard, in frames.</summary>
    public long Position
    {
        get
        {
            try
            {
                if (_player.PlaybackState == NAudio.Wave.PlaybackState.Playing)
                    _position = _stream.GetPosition(_player.GetPosition() / _stream.WaveFormat.BlockAlign);
            }
            catch (COMException)
            {
                // The device is gone. Stopped is about to be raised; the last known position remains.
            }

            return _position;
        }
    }

    /// <summary>
    /// Opens the device. If exclusive mode is requested but the device refuses it, shared mode is used instead.
    /// </summary>
    public static AudioOutput Create(TrackSource source, long startFrame, MMDevice device, bool exclusive, float gain)
    {
        var channels = Math.Max(2, source.Channels);

        using var client = device.CreateAudioClient();

        if (exclusive && FindExclusiveFormat(client, source.SampleRate, channels) is { } exclusiveFormat)
        {
            try
            {
                return new AudioOutput(source, startFrame, device, exclusiveFormat, exclusive: true, gain);
            }
            catch (COMException)
            {
                // The device is in use, or exclusive mode is turned off for it in Windows.
            }
        }

        var sharedFormat = new WaveFormatExtensible(client.MixFormat.SampleRate, 32, channels, true, 32, GetChannelMask(channels));
        return new AudioOutput(source, startFrame, device, sharedFormat, exclusive: false, gain);
    }

    public void Play() => _player.Play();

    public void Seek(long frame) => _stream.Seek(frame);

    public void SetGain(float gain) => _stream.SetGain(gain);

    public void Dispose()
    {
        _player.Dispose();
        _input.Dispose();
        _stream.Dispose();
    }

    private static WaveFormatExtensible? FindExclusiveFormat(AudioClient client, int sampleRate, int channels)
    {
        // The most precise format first. Less precise audio is padded with zero bits, which does not change it.
        ReadOnlySpan<(int Container, int Valid)> candidates = [(32, 32), (32, 24), (24, 24), (16, 16)];
        foreach (var (container, valid) in candidates)
        {
            var format = new WaveFormatExtensible(sampleRate, container, channels, false, valid, GetChannelMask(channels));
            try
            {
                if (client.IsFormatSupported(AudioClientShareMode.Exclusive, format))
                    return format;
            }
            catch (COMException)
            {
                // Some drivers report unsupported formats as errors.
            }
        }

        return null;
    }

    private static int GetChannelMask(int channels) => channels switch
    {
        2 => 0x3,   // front left and right
        4 => 0x33,  // quadraphonic
        6 => 0x3F,  // 5.1
        8 => 0x63F, // 7.1
        _ => (1 << channels) - 1
    };

    private static string Describe(int sourceRate, WaveFormatExtensible format, bool exclusive)
    {
        var rate = $"{format.SampleRate / 1000.0:0.#} kHz";
        if (exclusive)
            return $"Exclusive: {rate}, {format.ValidBitsPerSample} bit";

        return sourceRate == format.SampleRate
            ? $"Shared: {rate}"
            : $"Shared: resampled to {rate}";
    }
}
