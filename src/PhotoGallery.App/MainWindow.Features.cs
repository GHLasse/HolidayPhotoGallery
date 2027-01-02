using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoGallery.Core.Editing;

namespace PhotoGallery.App;

// AI buttons are hidden when AI is off, and the menus of online services the user doesn't use.
public sealed partial class MainWindow
{
    private static Visibility VisibleIf(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private void ApplyFeatures()
    {
        var ai = ViewModel.AiAllowed;
        PeopleTab.Visibility = VisibleIf(ai);
        if (!ai && _workspace == Workspace.People)
            ShowWorkspace(Workspace.Library);

        AutoTagButton.Visibility = VisibleIf(ViewModel.TaggingAllowed);
        RetouchEraseButton.Visibility = NoiseAiButton.Visibility = SharpenAiButton.Visibility = ScaleUpSection.Visibility = VisibleIf(ai);
        FindRedEyesButton.Visibility = VisibleIf(ai && ChosenRetouchTool != RetouchTool.Eyeshine);
        foreach (var (key, button, _, _) in _lookButtons)
        {
            if (key is not null && Looks.Find(key) is { Beauty: true })
                button.Visibility = VisibleIf(ai);
        }

        var google = ViewModel.UsesGooglePhotos;
        var oneDrive = ViewModel.UsesOneDrive;
        CloudFilter.Visibility = VisibleIf(google || oneDrive);
        OnGoogleItem.Visibility = NotOnGoogleItem.Visibility = VisibleIf(google);
        OnOneDriveItem.Visibility = NotOnOneDriveItem.Visibility = VisibleIf(oneDrive);
        CloudSeparator.Visibility = VisibleIf(google && oneDrive);
        if (!google)
            ViewModel.OnGoogleOnly = ViewModel.NotOnGoogleOnly = false;
        if (!oneDrive)
            ViewModel.OnOneDriveOnly = ViewModel.NotOnOneDriveOnly = false;
    }

    // Menu items inside templates: set each time their menu is built.
    private void GoogleMenu_Loaded(object sender, RoutedEventArgs e) =>
        ((FrameworkElement)sender).Visibility = VisibleIf(ViewModel.UsesGooglePhotos);

    private void OneDriveMenu_Loaded(object sender, RoutedEventArgs e) =>
        ((FrameworkElement)sender).Visibility = VisibleIf(ViewModel.UsesOneDrive);

    // For items that are shown only sometimes (an album): these only ever hide.
    private void GoogleAlbumMenu_Loaded(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.UsesGooglePhotos)
            ((MenuFlyoutItem)sender).Visibility = Visibility.Collapsed;
    }

    private void OneDriveAlbumMenu_Loaded(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.UsesOneDrive)
            ((MenuFlyoutItem)sender).Visibility = Visibility.Collapsed;
    }
}
