using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Albums;
using PhotoGallery.Core.Library;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

/// <summary>The dialogs of New folder, Rename and Delete in the folder tree's right-click menu.</summary>
public sealed partial class MainWindow
{
    private async void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        if (TagOf<FolderNodeViewModel>(sender) is not { } parent)
            return;
        var suggested = NewAlbum.FreeFolder(parent.FullPath, Tr("New folder")) is { } free ? Path.GetFileName(free) : "";
        if (await AskFolderNameAsync(Tr("New folder"), Tr("Create"), parent.FullPath, suggested, current: null) is not { } name)
            return;
        ViewModel.NewFolder(parent.FullPath, name);
        if (FolderTree.ContainerFromItem(parent) is TreeViewItem item)
        {
            parent.PrepareToExpand();
            item.IsExpanded = true;
        }
    }

    private async void RenameFolder_Click(object sender, RoutedEventArgs e)
    {
        if (TagOf<FolderNodeViewModel>(sender) is not { } folder ||
            Path.GetDirectoryName(folder.FullPath) is not { } parent ||
            !ViewModel.CanChangeFolder(folder.FullPath) || !await LeaveViewerAskingAsync())
            return;
        var current = Path.GetFileName(folder.FullPath);
        if (await AskFolderNameAsync(Tr("Rename folder"), Tr("Rename"), parent, current, folder.FullPath) is { } name &&
            name != current)
            await ViewModel.RenameFolderAsync(folder.FullPath, name);
    }

    private async void DeleteFolder_Click(object sender, RoutedEventArgs e)
    {
        if (TagOf<FolderNodeViewModel>(sender) is not { } folder ||
            !ViewModel.CanChangeFolder(folder.FullPath) || !await LeaveViewerAskingAsync())
            return;
        var path = folder.FullPath;
        var (content, inCloud) = await Task.Run(() => (
            FolderActions.Count(path),
            AlbumFile.FindAlbums(path).Any(ViewModel.IsCloudLinked)));

        var holds = new List<string>();
        if (content.Photos > 0)
            holds.Add(Tr("Photos: {0:N0}", content.Photos));
        if (content.Videos > 0)
            holds.Add(Tr("Videos: {0:N0}", content.Videos));
        if (content.OtherFiles > 0)
            holds.Add(Tr("Other files: {0:N0}", content.OtherFiles));
        if (content.Folders > 0)
            holds.Add(Tr("Folders inside: {0:N0}", content.Folders));

        var text = new StackPanel { Spacing = 12 };
        void Add(string line) => text.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        if (holds.Count == 0)
        {
            Add(Tr("This folder is empty. It moves to the Recycle Bin."));
        }
        else
        {
            Add(string.Join("\n", holds));
            Add(Tr("The folder and everything in it move to the Recycle Bin."));
        }
        if (inCloud)
            Add(Tr("Copies in Google Photos or OneDrive stay there."));

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = Tr("Delete the folder {0}?", Path.GetFileName(path)),
            Content = text,
            PrimaryButtonText = Tr("Delete"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowThemedAsync() == ContentDialogResult.Primary)
            await ViewModel.DeleteFolderAsync(path, WindowHandle);
    }

    private async Task<string?> AskFolderNameAsync(string title, string accept, string parent, string suggested, string? current)
    {
        var box = new TextBox { Text = suggested };
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.8 };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = title,
            Content = new StackPanel { Spacing = 8, MinWidth = 320, Children = { box, problem } },
            PrimaryButtonText = accept,
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        void Check()
        {
            var found = FolderActions.CheckName(parent, box.Text, current);
            dialog.IsPrimaryButtonEnabled = found == FolderNameProblem.None;
            problem.Text = found switch
            {
                FolderNameProblem.NotAllowed => Tr("This name can’t be used for a folder."),
                FolderNameProblem.Taken => Tr("There is already a file or folder with this name."),
                _ => "",
            };
        }
        box.TextChanged += (_, _) => Check();
        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };
        Check();
        return await dialog.ShowThemedAsync() == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }
}
