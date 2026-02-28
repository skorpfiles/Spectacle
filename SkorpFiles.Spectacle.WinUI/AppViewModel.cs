using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media.Imaging;
using SkorpFiles.Spectacle.Core;
using SkorpFiles.Spectacle.Core.Contracts;
using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Storage;
using static System.Net.WebRequestMethods;

namespace SkorpFiles.Spectacle.WinUI;

public partial class AppViewModel : ObservableObject
{
    private readonly PlayerService _player;
    private readonly DispatcherQueue _ui;

    private bool _isUserSeeking;

    public AppViewModel(PlayerService player, DispatcherQueue ui)
    {
        _player = player;
        _ui = ui;

        // Подписки на события “движка” (они могут приходить не из UI потока)
        _player.Engine.PlaybackStateChanged += (_, st) => _ui.TryEnqueue(() =>
        {
            IsPlaying = st == PlaybackState.Playing;
            PlayPauseText = IsPlaying ? "Pause" : "Play";
        });

        _player.Engine.DurationChanged += (_, dur) => _ui.TryEnqueue(() =>
        {
            TotalTime = FormatTime(dur);
            ProgressMax = Math.Max(1, dur.TotalSeconds);
        });

        _player.Engine.PositionChanged += (_, pos) => _ui.TryEnqueue(() =>
        {
            CurrentTime = FormatTime(pos);
            if (!_isUserSeeking) ProgressValue = pos.TotalSeconds;
        });

        Volume = 0.8;
    }

    // ---------- Bindable properties ----------
    [ObservableProperty] private string artist = "—";
    [ObservableProperty] private string title = "—";
    [ObservableProperty] private string albumYear = "—";

    [ObservableProperty] private BitmapImage? coverImage;

    [ObservableProperty] private string currentTime = "00:00";
    [ObservableProperty] private string totalTime = "00:00";

    [ObservableProperty] private double progressMax = 1;
    [ObservableProperty] private double progressValue = 0;

    [ObservableProperty] private double volume; // 0..1

    partial void OnVolumeChanged(double value)
        => _player.Engine.Volume = Math.Clamp(value, 0, 1);

    [ObservableProperty] private bool isPlaying;
    [ObservableProperty] private string playPauseText = "Play";

    // ---------- Public API for View ----------
    public async Task OpenAndAutoplayAsync(StorageFile file)
    {
        var info = await _player.OpenAsync(file);

        Artist = string.IsNullOrWhiteSpace(info.Artist) ? "Unknown artist" : info.Artist!;
        Title = string.IsNullOrWhiteSpace(info.Title) ? Path.GetFileNameWithoutExtension(info.FileName) : info.Title!;
        var year = info.Year is uint y ? y.ToString() : "—";
        AlbumYear = $"{(string.IsNullOrWhiteSpace(info.Album) ? "Unknown album" : info.Album)} • {year}";

        CoverImage = await CreateCoverAsync(info.CoverBytes);

        // сброс seekbar
        ProgressValue = 0;
        CurrentTime = "00:00";

        _player.Engine.Play();
    }

    // ---------- Commands ----------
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

    // ---------- Seek helpers ----------
    public void BeginSeek() => _isUserSeeking = true;

    public void EndSeek()
    {
        _isUserSeeking = false;
        _player.Engine.Seek(TimeSpan.FromSeconds(ProgressValue));
    }

    // ---------- Utils ----------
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
        await bmp.SetSourceAsync(ms.AsRandomAccessStream());
        return bmp;
    }
}