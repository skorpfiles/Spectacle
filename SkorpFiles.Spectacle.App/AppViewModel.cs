using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkorpFiles.Spectacle.Core;
using SkorpFiles.Spectacle.Core.Contracts;
using System.IO;
using System.Text;
using System.Windows.Media.Imaging;
using Windows.Storage;
using System.Threading.Tasks;

namespace SkorpFiles.Spectacle.App;

public partial class AppViewModel : ObservableObject
{
    private readonly PlayerService _player;
    private readonly System.Windows.Threading.Dispatcher _ui;

    private bool _isUserSeeking;

    private TrackInfo? _track;
    private int? _outputSampleRate; // in Hz, unknown until the track starts playing

    public AppViewModel(PlayerService player, System.Windows.Threading.Dispatcher ui)
    {
        _player = player;
        _ui = ui;

        // The handlers are queued rather than invoked synchronously, so that the UI never blocks the engine's threads.
        _player.Engine.PlaybackStateChanged += (_, st) => _ui.InvokeAsync(() =>
        {
            IsPlaying = st == PlaybackState.Playing;
            if (IsPlaying)
                ErrorMessage = string.Empty;
        });

        _player.Engine.DurationChanged += (_, dur) => _ui.InvokeAsync(() =>
        {
            TotalTime = FormatTime(dur);
            ProgressMax = Math.Max(1, dur.TotalSeconds);
        });

        _player.Engine.PositionChanged += (_, pos) => _ui.InvokeAsync(() =>
        {
            CurrentTime = FormatTime(pos);
            if (!_isUserSeeking) 
                ProgressValue = pos.TotalSeconds;
        });

        _player.Engine.PlaybackFailed += (_, message) => _ui.InvokeAsync(() => ErrorMessage = $"Playback stopped: {message}");
        _player.Engine.OutputSampleRateChanged += (_, sampleRate) => _ui.InvokeAsync(() =>
        {
            _outputSampleRate = sampleRate;
            TrackProperties = GetTrackProperties(_track);
        });

        Volume = 0.8;
    }

    [ObservableProperty] private string artist = string.Empty;
    [ObservableProperty] private string title = string.Empty;
    [ObservableProperty] private string albumYear = string.Empty;

    [ObservableProperty] private string trackProperties = string.Empty;

    [ObservableProperty] private string errorMessage = string.Empty;

    [ObservableProperty] private BitmapImage? coverImage;

    [ObservableProperty] private string currentTime = FormatTime(TimeSpan.Zero);
    [ObservableProperty] private string totalTime = FormatTime(TimeSpan.Zero);

    [ObservableProperty] private double progressMax = 1;
    [ObservableProperty] private double progressValue = 0;

    [ObservableProperty] private double volume;

    partial void OnVolumeChanged(double value)
        => _player.Engine.Volume = Math.Clamp(value, 0, 1);

    [ObservableProperty] private bool exclusiveMode;

    partial void OnExclusiveModeChanged(bool value)
        => _player.Engine.ExclusiveMode = value;

    [ObservableProperty] private bool isPlaying;

    public async Task OpenAndAutoplayAsync(string path)
    {
        ErrorMessage = string.Empty;

        TrackInfo info;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            info = await _player.OpenAsync(file);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Can't open {Path.GetFileName(path)}: {ex.Message.Trim()}";
            return;
        }

        Artist = string.IsNullOrWhiteSpace(info.Artist) ? string.Empty : info.Artist!;
        Title = string.IsNullOrWhiteSpace(info.Title) ? Path.GetFileNameWithoutExtension(info.FileName) : info.Title!;
        var year = info.Year is uint y ? y.ToString() : null;
        var album = string.IsNullOrWhiteSpace(info.Album) ? null : info.Album;
        AlbumYear = $"{album ?? string.Empty}{(year != null && album != null ? " • " : string.Empty)}{year ?? string.Empty}";
        _track = info;
        _outputSampleRate = null;
        TrackProperties = GetTrackProperties(info);

        // Asynchronously create the cover bitmap off the UI thread and assign the result when ready.
        CoverImage = await CreateCoverBitmapAsync(info.CoverBytes);

        ProgressValue = 0;
        CurrentTime = FormatTime(TimeSpan.Zero);

        _player.Engine.Play();
    }

    private string GetTrackProperties(TrackInfo? info)
    {
        var result = new StringBuilder();
        if (info is null) 
            return result.ToString();

        if ((info.BitrateKbps ?? 0) > 0)
            result.Append($"{info.BitrateKbps?.ToString()} kbps ");

        if (info.SampleRateKHz is > 0 and var fileSampleRate)
        {
            // Show what is really heard: a higher output rate adds no detail to the track, and a lower one removes some.
            var heardSampleRate = Math.Min(fileSampleRate, _outputSampleRate / 1000.0 ?? fileSampleRate);
            result.Append($"{heardSampleRate:0.#} kHz ");
        }

        if ((info.BitsPerSample ?? 0) > 0)
            result.Append($"{info.BitsPerSample} bit ");

        if (info.FileName.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
        {
            result.Append("MP3");
        }
        else if (info.FileName.EndsWith(".flac", StringComparison.OrdinalIgnoreCase))
        {
            result.Append("FLAC");
        }
        else if (info.FileName.EndsWith(".wma", StringComparison.OrdinalIgnoreCase))
        {
            result.Append("WMA");
        }
        else if (info.FileName.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            result.Append("WAV");
        }
        else if (info.FileName.EndsWith(".aiff", StringComparison.OrdinalIgnoreCase)
            || info.FileName.EndsWith(".aif", StringComparison.OrdinalIgnoreCase))
        {
            result.Append("AIFF");
        }
        return result.ToString();
    }

    [RelayCommand]
    private void PlayPause()
    {
        if (IsPlaying) _player.Engine.Pause();
        else _player.Engine.Play();
    }

    [RelayCommand]
    private void Stop()
    {
        _player.Engine.Stop();
        ProgressValue = 0;
        CurrentTime = FormatTime(TimeSpan.Zero);
    }

    public void BeginSeek() => _isUserSeeking = true;

    public void EndSeek()
    {
        _isUserSeeking = false;
        _player.Engine.Seek(TimeSpan.FromSeconds(ProgressValue));
    }

    private static string FormatTime(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalHours >= 1)
            return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        return $"{t.Minutes:00}:{t.Seconds:00}";
    }

    private static Task<BitmapImage?> CreateCoverBitmapAsync(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
            return Task.FromResult<BitmapImage?>(null);

        return Task.Run(() =>
        {
            try
            {
                using var ms = new MemoryStream(bytes);
                BitmapImage bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = ms;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch (Exception)
            {
                // A damaged or unsupported cover picture must not prevent the track from playing.
                return null;
            }
        });
    }
}
