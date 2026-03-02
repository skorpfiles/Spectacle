using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkorpFiles.Spectacle.Core;
using SkorpFiles.Spectacle.Core.Contracts;
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Windows.Storage;

namespace SkorpFiles.Spectacle.App;

public partial class AppViewModel : ObservableObject
{
    private readonly PlayerService _player;
    private readonly System.Windows.Threading.Dispatcher _ui;

    private bool _isUserSeeking;

    public AppViewModel(PlayerService player, System.Windows.Threading.Dispatcher ui)
    {
        _player = player;
        _ui = ui;

        _player.Engine.PlaybackStateChanged += (_, st) => _ui.Invoke(() =>
        {
            IsPlaying = st == PlaybackState.Playing;
            PlayPauseText = IsPlaying ? "Pause" : "Play";
        });

        _player.Engine.DurationChanged += (_, dur) => _ui.Invoke(() =>
        {
            TotalTime = FormatTime(dur);
            ProgressMax = Math.Max(1, dur.TotalSeconds);
        });

        _player.Engine.PositionChanged += (_, pos) => _ui.Invoke(() =>
        {
            CurrentTime = FormatTime(pos);
            if (!_isUserSeeking) ProgressValue = pos.TotalSeconds;
        });

        Volume = 0.8;
    }

    [ObservableProperty] private string artist = "";
    [ObservableProperty] private string title = "";
    [ObservableProperty] private string albumYear = "";

    [ObservableProperty] private string trackProperties = "";

    [ObservableProperty] private BitmapImage? coverImage;

    [ObservableProperty] private string currentTime = "00:00";
    [ObservableProperty] private string totalTime = "00:00";

    [ObservableProperty] private double progressMax = 1;
    [ObservableProperty] private double progressValue = 0;

    [ObservableProperty] private double volume;

    partial void OnVolumeChanged(double value)
        => _player.Engine.Volume = Math.Clamp(value, 0, 1);

    [ObservableProperty] private bool isPlaying;
    [ObservableProperty] private string playPauseText = "Play";

    public async Task OpenAndAutoplayAsync(StorageFile file)
    {
        var info = await _player.OpenAsync(file);

        Artist = string.IsNullOrWhiteSpace(info.Artist) ? "" : info.Artist!;
        Title = string.IsNullOrWhiteSpace(info.Title) ? Path.GetFileNameWithoutExtension(info.FileName) : info.Title!;
        var year = info.Year is uint y ? y.ToString() : null;
        var album = string.IsNullOrWhiteSpace(info.Album) ? null : info.Album;
        AlbumYear = $"{album ?? ""}{(year != null && album != null ? " • " : "")}{year ?? ""}";
        TrackProperties = GetTrackProperties(info);

        CoverImage = await CreateCoverAsync(info.CoverBytes);

        ProgressValue = 0;
        CurrentTime = "00:00";

        _player.Engine.Play();
    }

    private string GetTrackProperties(TrackInfo? info)
    {
        var result = new StringBuilder();
        if (info is null) 
            return result.ToString();

        if ((info.BitrateKbps ?? 0) > 0)
            result.Append($"{info.BitrateKbps?.ToString()} kbps ");

        if ((info.SampleRateKHz ?? 0) > 0)
            result.Append($"{info.SampleRateKHz?.ToString("0.#")} kHz ");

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
        CurrentTime = "00:00";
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

    private static async Task<BitmapImage?> CreateCoverAsync(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0) return null;

        var bmp = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        ms.Seek(0, SeekOrigin.Begin);
        bmp.BeginInit();
        bmp.StreamSource = ms;
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}
