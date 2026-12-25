using NAudio.Wave;

namespace SkorpFiles.Spectacle.Core.Playback;

/// <summary>
/// Decodes a track ahead of playback on its own thread, so that a slow disk or network does not interrupt the sound.
/// </summary>
internal sealed class ReadAheadBuffer : ISampleProvider, IDisposable
{
    private const double CapacitySeconds = 2;
    private const double ChunkSeconds = 0.1;

    // How long the audio thread may wait for the decoder before it plays silence instead.
    private const int MaxWaitMs = 50;

    private readonly TrackSource _source;
    private readonly float[] _chunk;
    private readonly float[] _ring;
    private readonly Thread _thread;

    // Held while the decoder is in use. Always taken before _gate.
    private readonly object _decoderGate = new();

    // Protects the fields below.
    private readonly object _gate = new();
    private int _readIndex;
    private int _count;
    private bool _endOfTrack;
    private bool _disposed;
    private Exception? _error;
    private long _silentFrames;

    public ReadAheadBuffer(TrackSource source)
    {
        _source = source;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.SampleRate, source.Channels);
        _chunk = new float[(int)(source.SampleRate * ChunkSeconds) * source.Channels];
        _ring = new float[(int)(source.SampleRate * CapacitySeconds) * source.Channels];
        _thread = new Thread(DecodeLoop) { IsBackground = true, Name = "Spectacle decoder", Priority = ThreadPriority.AboveNormal };
    }

    public WaveFormat WaveFormat { get; }

    /// <summary>Frames of silence played since the last seek because the decoder was late.</summary>
    public long SilentFrames
    {
        get { lock (_gate) return _silentFrames; }
    }

    public void Start(long frame)
    {
        Seek(frame, flush => flush());
        _thread.Start();
    }

    /// <summary>
    /// Moves to another position. The old audio remains available until the new audio is decoded; then
    /// <paramref name="commit"/> is called with the action that replaces one with the other.
    /// </summary>
    public void Seek(long frame, Action<Action> commit)
    {
        lock (_decoderGate)
        {
            _source.Seek(frame);
            var read = _source.Read(_chunk);

            commit(() =>
            {
                lock (_gate)
                {
                    _readIndex = 0;
                    _count = 0;
                    _error = null;
                    _silentFrames = 0;
                    Append(read);
                }
            });
        }
    }

    public int Read(Span<float> buffer)
    {
        lock (_gate)
        {
            var deadline = Environment.TickCount64 + MaxWaitMs;
            while (_count < buffer.Length && !_endOfTrack && _error is null && !_disposed)
            {
                var wait = (int)(deadline - Environment.TickCount64);
                if (wait <= 0 || !Monitor.Wait(_gate, wait))
                    break;
            }

            if (_count == 0 && _error is not null)
                throw new InvalidOperationException(_error.Message, _error);

            var read = Math.Min(_count, buffer.Length);
            var tail = Math.Min(read, _ring.Length - _readIndex);
            _ring.AsSpan(_readIndex, tail).CopyTo(buffer);
            _ring.AsSpan(0, read - tail).CopyTo(buffer[tail..]);
            _readIndex = (_readIndex + read) % _ring.Length;
            _count -= read;
            Monitor.PulseAll(_gate);

            if (read == buffer.Length || _endOfTrack || _error is not null)
                return read;

            // The decoder is late. Keep the stream going, because a short read would mean the end of the track.
            buffer[read..].Clear();
            _silentFrames += (buffer.Length - read) / WaveFormat.Channels;
            return buffer.Length;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            Monitor.PulseAll(_gate);
        }

        if (_thread.IsAlive)
            _thread.Join();
    }

    private void DecodeLoop()
    {
        while (true)
        {
            lock (_gate)
            {
                while (!_disposed && !HasWork())
                    Monitor.Wait(_gate);
                if (_disposed)
                    return;
            }

            lock (_decoderGate)
            {
                // A seek may have changed the state while this thread was waiting for the decoder.
                lock (_gate)
                {
                    if (!HasWork())
                        continue;
                }

                var read = 0;
                Exception? error = null;
                try
                {
                    read = _source.Read(_chunk);
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                lock (_gate)
                {
                    _error = error;
                    if (error is null)
                        Append(read);
                    else
                        Monitor.PulseAll(_gate);
                }
            }
        }
    }

    private bool HasWork() => !_endOfTrack && _error is null && _ring.Length - _count >= _chunk.Length;

    // Must be called with _gate held.
    private void Append(int samples)
    {
        var writeIndex = (_readIndex + _count) % _ring.Length;
        var tail = Math.Min(samples, _ring.Length - writeIndex);
        _chunk.AsSpan(0, tail).CopyTo(_ring.AsSpan(writeIndex));
        _chunk.AsSpan(tail, samples - tail).CopyTo(_ring);
        _count += samples;
        _endOfTrack = samples == 0;
        Monitor.PulseAll(_gate);
    }
}
