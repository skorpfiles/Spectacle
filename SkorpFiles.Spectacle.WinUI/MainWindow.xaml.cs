using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using SkorpFiles.Spectacle.Core;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace SkorpFiles.Spectacle.WinUI;

public sealed partial class MainWindow : Window
{
    public AppViewModel Vm { get; }

    private static readonly string[] AllowedExt = [".mp3", ".wav", ".flac", ".wma"];

    public MainWindow()
    {
        InitializeComponent();

        Debug.WriteLine("BaseDirectory = " + AppContext.BaseDirectory);

        var ff = Directory.EnumerateFiles(AppContext.BaseDirectory, "FFmpegInteropX*", SearchOption.TopDirectoryOnly).ToArray();
        Debug.WriteLine("FFmpegInteropX* files:\n" + string.Join("\n", ff.Select(Path.GetFileName)));

        var av = Directory.EnumerateFiles(AppContext.BaseDirectory, "av*.dll", SearchOption.TopDirectoryOnly).Take(50).ToArray();
        Debug.WriteLine("av*.dll files count = " + av.Length);

        // “Ручная DI” без контейнера: UI не тянет NuGet проигрывания/тегов
        var engine = new FfmpegAudioPlaybackEngine();
        var meta = new TagLibMetadataReader();
        var player = new PlayerService(engine, meta);

        Vm = new AppViewModel(player, DispatcherQueue);
    }

    private async void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker
        {
            SuggestedStartLocation = PickerLocationId.MusicLibrary,
            ViewMode = PickerViewMode.List
        };
        foreach (var ext in AllowedExt) picker.FileTypeFilter.Add(ext);

        nint hwnd = WindowNative.GetWindowHandle(this);
        InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        await Vm.OpenAndAutoplayAsync(file);
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Drop audio file to play";
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = true;
        e.Handled = true;
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        var items = await e.DataView.GetStorageItemsAsync();
        var file = items.OfType<StorageFile>().FirstOrDefault();
        if (file is null) return;

        if (!AllowedExt.Contains(Path.GetExtension(file.Name), StringComparer.OrdinalIgnoreCase))
            return;

        await Vm.OpenAndAutoplayAsync(file);
    }

    private void ProgressSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
        => Vm.BeginSeek();

    private void ProgressSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
        => Vm.EndSeek();
}
