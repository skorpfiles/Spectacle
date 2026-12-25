using System.ComponentModel;
using System.Windows.Threading;
using Windows.Media;

namespace SkorpFiles.Spectacle.App;

/// <summary>
/// Connects the player to the media keys and to the media controls of Windows.
/// </summary>
internal sealed class SystemMediaControls
{
    private readonly SystemMediaTransportControls _controls;
    private readonly AppViewModel _vm;
    private readonly Dispatcher _ui;

    public SystemMediaControls(IntPtr window, AppViewModel vm, Dispatcher ui)
    {
        _vm = vm;
        _ui = ui;

        _controls = SystemMediaTransportControlsInterop.GetForWindow(window);
        _controls.IsPlayEnabled = true;
        _controls.IsPauseEnabled = true;
        _controls.IsStopEnabled = true;
        _controls.PlaybackStatus = MediaPlaybackStatus.Closed;
        _controls.ButtonPressed += OnButtonPressed;

        _vm.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        _ui.InvokeAsync(() =>
        {
            switch (button)
            {
                case SystemMediaTransportControlsButton.Play when !_vm.IsPlaying:
                case SystemMediaTransportControlsButton.Pause when _vm.IsPlaying:
                    _vm.PlayPauseCommand.Execute(null);
                    break;
                case SystemMediaTransportControlsButton.Stop:
                    _vm.StopCommand.Execute(null);
                    break;
            }
        });
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppViewModel.IsPlaying):
                _controls.PlaybackStatus = _vm.IsPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
                break;

            case nameof(AppViewModel.Title):
            case nameof(AppViewModel.Artist):
                var display = _controls.DisplayUpdater;
                display.Type = MediaPlaybackType.Music;
                display.MusicProperties.Title = _vm.Title;
                display.MusicProperties.Artist = _vm.Artist;
                display.Update();
                break;
        }
    }
}
