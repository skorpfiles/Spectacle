using SkorpFiles.Spectacle.Core;
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace SkorpFiles.Spectacle.App
{
    public partial class MainWindow : Window
    {
        public AppViewModel Vm { get; }

        private readonly PlayerService _player;

        private readonly SystemMediaControls _mediaControls;

        private static readonly string[] AllowedExt = [".mp3", ".wav", ".flac", ".wma", ".m4a", ".aac", ".aiff", ".aif"];

        public MainWindow()
        {
            InitializeComponent();

            var engine = new WasapiPlaybackEngine();
            var meta = new TagLibMetadataReader();
            _player = new PlayerService(engine, meta);

            Vm = new AppViewModel(_player, Dispatcher);

            Root.DataContext = Vm;

            _mediaControls = new SystemMediaControls(new WindowInteropHelper(this).EnsureHandle(), Vm, Dispatcher);
        }

        protected override void OnClosed(EventArgs e)
        {
            _player.Dispose();
            base.OnClosed(e);
        }

        private async void OpenFile_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Audio Files (*.mp3;*.wav;*.flac;*.wma;*.m4a;*.aac;*.aiff;*.aif)|*.mp3;*.wav;*.flac;*.wma;*.m4a;*.aac;*.aiff;*.aif|All Files (*.*)|*.*",
                InitialDirectory = System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyMusic)
            };

            if (dialog.ShowDialog() == true)
            {
                await Vm.OpenAndAutoplayAsync(dialog.FileName);
            }
        }

        private void Root_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private async void Root_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files.Length > 0)
                {
                    var filePath = files[0];
                    if (AllowedExt.Contains(Path.GetExtension(filePath), StringComparer.OrdinalIgnoreCase))
                    {
                        await Vm.OpenAndAutoplayAsync(filePath);
                    }
                }
            }
            e.Handled = true;
        }

        private void ProgressSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
            => Vm.BeginSeek();

        private void ProgressSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
            => Vm.EndSeek();
    }
}