using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Albums;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

/// <summary>The album view, and making folders albums from the folder tree.</summary>
public sealed partial class MainWindow
{
    private void FillAlbumSortCombo()
    {
        foreach (var (_, label) in MainViewModel.AlbumSorts)
            AlbumSortCombo.Items.Add(label);
        AlbumSortCombo.SelectedIndex = ViewModel.AlbumSortIndex;
    }

    private void AlbumSortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AlbumSortCombo.SelectedIndex >= 0)
            ViewModel.AlbumSortIndex = AlbumSortCombo.SelectedIndex;
    }

    private void AlbumGrid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is AlbumViewModel album)
        {
            _ = album.EnsureCoverAsync();
            TintAlbumTile(args.ItemContainer, album);
        }
    }

    // A palette with accents gives each album a coloured edge along the bottom, the same one every time.
    private static void TintAlbumTile(ContentControl container, AlbumViewModel album)
    {
        if (container.ContentTemplateRoot is not Grid tile)
            return;
        var accent = CurrentShades?.AccentFor(album.Name);
        tile.BorderBrush = accent is { } colour ? new SolidColorBrush(ToColor(colour)) : null;
        tile.BorderThickness = new Thickness(0, 0, 0, accent is null ? 0 : 4);
    }

    /// <summary>Re-tints the tiles already on screen after the palette changed.</summary>
    private void TintAlbumTiles()
    {
        foreach (var album in ViewModel.Albums)
        {
            if (AlbumGrid.ContainerFromItem(album) is GridViewItem container)
                TintAlbumTile(container, album);
        }
    }

    private void AlbumGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AlbumViewModel album)
            ViewModel.OpenAlbum(album);
    }

    private static T? TagOf<T>(object sender) where T : class => (sender as FrameworkElement)?.Tag as T;

    private async void MakeAlbum_Click(object sender, RoutedEventArgs e)
    {
        if (TagOf<FolderNodeViewModel>(sender) is { } folder)
            await ViewModel.SetAlbumAsync(folder.FullPath, true);
    }

    private async void UnmakeAlbum_Click(object sender, RoutedEventArgs e)
    {
        if (TagOf<FolderNodeViewModel>(sender) is { } folder)
            await ViewModel.SetAlbumAsync(folder.FullPath, false);
    }

    private async void MakeSubfolderAlbums_Click(object sender, RoutedEventArgs e)
    {
        if (TagOf<FolderNodeViewModel>(sender) is { } folder)
            await ViewModel.MakeSubfoldersAlbumsAsync(folder);
    }

    private async void RenameFolderAlbum_Click(object sender, RoutedEventArgs e)
    {
        if (TagOf<FolderNodeViewModel>(sender) is { } folder)
            await RenameAlbumAsync(folder.FullPath);
    }

    private async void RenameAlbumTile_Click(object sender, RoutedEventArgs e)
    {
        if (TagOf<AlbumViewModel>(sender) is { } album)
            await RenameAlbumAsync(album.Folder);
    }

    private async void UnmakeAlbumTile_Click(object sender, RoutedEventArgs e)
    {
        if (TagOf<AlbumViewModel>(sender) is { } album)
            await ViewModel.SetAlbumAsync(album.Folder, false);
    }

    private string? _renamingAlbum;

    // Clicking the album's name above its photos turns it into a box to type the new name in.
    private void HeaderTitle_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (ViewModel.ShownAlbum is not { } folder)
            return;
        _renamingAlbum = folder;
        HeaderEdit.Text = ViewModel.CurrentAlbumName(folder);
        HeaderEdit.PlaceholderText = Path.GetFileName(folder);
        HeaderTitle.Visibility = Visibility.Collapsed;
        HeaderEdit.Visibility = Visibility.Visible;
        HeaderEdit.SelectAll();
        HeaderEdit.Focus(FocusState.Programmatic);
    }

    private async void HeaderEdit_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            await EndHeaderEditAsync(keep: true);
        }
        else if (e.Key == Windows.System.VirtualKey.Escape)
        {
            e.Handled = true;
            await EndHeaderEditAsync(keep: false);
        }
    }

    // Clicking elsewhere keeps what was typed, like renaming in File Explorer.
    private async void HeaderEdit_LostFocus(object sender, RoutedEventArgs e) => await EndHeaderEditAsync(keep: true);

    private async Task EndHeaderEditAsync(bool keep)
    {
        if (_renamingAlbum is not { } folder)
            return;
        _renamingAlbum = null;
        HeaderEdit.Visibility = Visibility.Collapsed;
        HeaderTitle.Visibility = Visibility.Visible;
        if (keep && HeaderEdit.Text.Trim() != ViewModel.CurrentAlbumName(folder))
            await ViewModel.RenameAlbumAsync(folder, HeaderEdit.Text);
    }

    private async Task RenameAlbumAsync(string folder)
    {
        var box = new TextBox
        {
            Text = ViewModel.CurrentAlbumName(folder),
            PlaceholderText = Path.GetFileName(folder),
        };
        box.SelectAll();
        var alsoFolder = new CheckBox { Content = Tr("Also rename the folder"), IsChecked = true };
        var linked = ViewModel.IsCloudLinked(folder);
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Rename album"),
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    box,
                    alsoFolder,
                    new TextBlock
                    {
                        Text = linked
                            ? Tr("Leave the box empty to use the folder's name. The album in Google Photos or OneDrive is renamed too.")
                            : Tr("Leave the box empty to use the folder's name."),
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = ThemeBrush("TextFillColorSecondaryBrush"),
                    },
                },
            },
            PrimaryButtonText = Tr("Rename"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowThemedAsync() == ContentDialogResult.Primary)
            await ViewModel.RenameAlbumAsync(folder, box.Text, alsoFolder.IsChecked == true);
    }

    // "New album from selection…": asks for the album's name, then makes a subfolder for the photos and moves
    // them into it. The line under the box shows the folder that will be made, so a left-out ":" or an added
    // " (2)" is no surprise.
    private async Task NewAlbumFromSelectionAsync()
    {
        var photos = CommandTargets();
        if (photos.Count == 0 || WaitsForBusyWork())
            return;
        if (ViewModel.NewAlbumParent(photos) is not { } parent)
        {
            ViewModel.Warn(Tr("Select photos from one folder to make an album of them."));
            return;
        }
        var box = new TextBox { Text = Tr("New album"), Header = Tr("Album name") };
        box.SelectAll();
        var where = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("TextFillColorSecondaryBrush") };
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("New album from {0}", MainViewModel.PhotoCount(photos.Count)),
            Content = new StackPanel { Spacing = 8, Children = { box, where } },
            PrimaryButtonText = Tr("Make album"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        void ShowWhere()
        {
            var folder = NewAlbum.FreeFolder(parent, box.Text);
            dialog.IsPrimaryButtonEnabled = folder is not null;
            where.Text = folder is null
                ? Tr("Type a name for the album.")
                : Tr("The photos move into the new folder {0}.", folder);
        }
        box.TextChanged += (_, _) => ShowWhere();
        ShowWhere();
        if (await dialog.ShowThemedAsync() != ContentDialogResult.Primary || NewAlbum.FolderName(box.Text).Length == 0)
            return;
        if (IsViewerOpen)
            CloseViewer();
        await ViewModel.CreateAlbumFromAsync(photos, parent, box.Text);
    }

    // Like File Explorer: right-clicking a photo outside the selection selects just that photo; inside the
    // selection, the menu is for all of it. The mouse is handled when the button goes down (SetUpClickToDeselect);
    // this is for the menu key and Shift+F10, and raised before the menu opens.
    private void PhotoGrid_ContextRequested(UIElement sender, ContextRequestedEventArgs e) => SelectForMenu(e.OriginalSource);

    private void SelectForMenu(object source)
    {
        if (ClickedPhoto(source) is not { } photo || PhotoGrid.SelectedItems.Contains(photo))
            return;
        PhotoGrid.SelectedItems.Clear();
        PhotoGrid.SelectedItem = photo;
    }

    private async void UseAsAlbumCover_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPhotos is [var photo])
            await ViewModel.UseAsAlbumCoverAsync(photo.Path);
    }
}
