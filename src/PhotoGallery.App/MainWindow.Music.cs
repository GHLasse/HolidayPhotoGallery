using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Music;
using Windows.Storage.Pickers;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

/// <summary>Settings › App › Slideshow music: the folders with the user's own music and the scan of them.</summary>
public sealed partial class MainWindow
{
    /// <summary>The "Slideshow music" part of the App tab. Folders are added and removed at once, not on Save.</summary>
    private StackPanel MusicSettings()
    {
        var folders = new StackPanel { Spacing = 4 };
        var status = ProgressText(() => ViewModel.MusicStatusTextAsync());

        void FillFolders()
        {
            folders.Children.Clear();
            foreach (var folder in ViewModel.MusicFolders.ToList())
            {
                var remove = new Button { Content = Tr("Remove") };
                remove.Click += (_, _) =>
                {
                    ViewModel.RemoveMusicFolder(folder);
                    FillFolders();
                };
                var row = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
                var path = new TextBlock { Text = folder, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                ToolTipService.SetToolTip(path, folder);
                Grid.SetColumn(remove, 1);
                row.Children.Add(path);
                row.Children.Add(remove);
                folders.Children.Add(row);
            }
        }
        FillFolders();

        var add = new Button { Content = Tr("Add music folder…") };
        add.Click += async (_, _) =>
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
            if (await picker.PickSingleFolderAsync() is { } folder)
            {
                ViewModel.AddMusicFolder(folder.Path);
                FillFolders();
            }
        };
        var scan = new Button { Content = Tr("Scan now") };
        scan.Click += (_, _) => _ = ViewModel.ScanMusicAsync();

        var beatStatus = ProgressText(() => ViewModel.BeatStatusTextAsync());
        // Settings is itself a dialog, and only one ContentDialog can be open: so no consent dialog here. The note under
        // the button says what the download is, and pressing the button is the agreement.
        var beatDownload = new Button
        {
            Content = Tr("Download the beat finder ({0:N0} MB)", BeatModel.DownloadSize / 1_000_000),
            Visibility = MainViewModel.IsBeatModelInstalled ? Visibility.Collapsed : Visibility.Visible,
        };
        var beatNote = new TextBlock
        {
            Text = Tr("The beat finder lets photos change in the rhythm of your own songs: on the first beat of a bar, or on the beats in between. It works on this PC, so no song is sent anywhere.") + " " +
                   Tr("It needs an AI model (Beat This!), which is downloaded once from GitHub and kept in the app's data folder."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
            Visibility = beatDownload.Visibility,
        };
        beatDownload.Click += async (_, _) =>
        {
            beatDownload.IsEnabled = false;
            var original = beatDownload.Content;
            try
            {
                var installed = await ViewModel.DownloadBeatModelAsync(new Progress<double>(p => beatDownload.Content = Tr("Downloading… {0:P0}", p)));
                beatDownload.Visibility = beatNote.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
            }
            finally
            {
                beatDownload.Content = original;
                beatDownload.IsEnabled = true;
            }
        };

        var moodStatus = ProgressText(() => ViewModel.MoodStatusTextAsync());
        var moodDownload = new Button
        {
            Content = Tr("Download the mood finder ({0:N0} MB)", ClapModel.DownloadSize / 1_000_000),
            Visibility = MainViewModel.IsClapModelInstalled ? Visibility.Collapsed : Visibility.Visible,
        };
        var moodNote = new TextBlock
        {
            Text = Tr("The mood finder listens to a few seconds of each of your songs, so slideshows can pick songs that suit the mood of the photos. It works on this PC, so no song is sent anywhere.") + " " +
                   Tr("It needs an AI model (CLAP), which is downloaded once from GitHub and kept in the app's data folder."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
            Visibility = moodDownload.Visibility,
        };
        moodDownload.Click += async (_, _) =>
        {
            moodDownload.IsEnabled = false;
            var original = moodDownload.Content;
            try
            {
                var installed = await ViewModel.DownloadClapModelAsync(new Progress<double>(p => moodDownload.Content = Tr("Downloading… {0:P0}", p)));
                moodDownload.Visibility = moodNote.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
            }
            finally
            {
                moodDownload.Content = original;
                moodDownload.IsEnabled = true;
            }
        };

        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = Tr("Slideshow music"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 8, 0, 0) },
                folders,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, scan } },
                status,
                beatStatus,
                beatDownload,
                beatNote,
                moodStatus,
                moodDownload,
                moodNote,
                new TextBlock
                {
                    Text = Tr("Your own songs can play during slideshows. They are only read, never changed or sent anywhere. Podcasts, audiobooks, very short or long files and one-star songs are left out."),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                },
            },
        };
    }
}
