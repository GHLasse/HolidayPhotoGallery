using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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

        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = Tr("Slideshow music"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], Margin = new Thickness(0, 8, 0, 0) },
                folders,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, scan } },
                status,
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
