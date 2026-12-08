using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Editing;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

// "Scale up" in the Edit pane (Lasse, 2026-12-01): HD, 4K or 8K by the photo's long edge. The AI upscaler draws the
// photo larger (4xNomosWebPhoto, or Real-ESRGAN for a blurry or compressed photo) and GFPGAN then draws its faces again; both run when the edit is saved, as its last step, because the
// preview can't show a photo larger than the screen anyway. Clicking the chosen size again turns it off. Sizes the
// photo already has are greyed out. How much of each restored face is used is decided by checking it still looks like
// the person (no slider, as there is no preview to judge by; Lasse, 2026-12-01).
public sealed partial class MainWindow
{
    private ScaleUpTarget _scaleUp;              // None: the photo keeps its size
    private CancellationTokenSource? _scaleUpDownload;

    private ToggleButton[] ScaleUpButtons => [ScaleUpHdButton, ScaleUp4kButton, ScaleUp8kButton];

    private async void ScaleUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: string tag } button || !int.TryParse(tag, out var edge))
            return;
        var target = (ScaleUpTarget)edge;
        var on = button.IsChecked == true;
        if (_viewerPixels is null || _scaleUpDownload is not null)
        {
            ShowScaleUp();
            return;
        }
        if (on && !await EnsureScaleUpModelsAsync())
        {
            ShowScaleUp();
            return;
        }
        ChangeEdit("scale-up", () => _scaleUp = on ? target : ScaleUpTarget.None, coalesce: false);
        ShowScaleUp();
    }

    /// <summary>The size buttons and the line saying what Save will make.</summary>
    private void ShowScaleUp()
    {
        if (ScaleUpInfo is null)
            return;
        var size = EditedSize();
        foreach (var button in ScaleUpButtons)
        {
            var target = (ScaleUpTarget)int.Parse((string)button.Tag);
            button.IsChecked = _scaleUp == target;
            // A size the photo already has (or will have, cropped) is no step up.
            button.IsEnabled = _scaleUpDownload is null && (size is not { } s || ScaleUp.TargetSize(s.Width, s.Height, target) is not null || _scaleUp == target);
        }
        // The line under the sizes only says what Save will make, or how the download goes; what Scale up does is
        // in the sparkle's tooltip (Lasse, 2026-12-08), so with no size chosen there is no line.
        ScaleUpStatus.Visibility = _scaleUpDownload is not null || _scaleUp != ScaleUpTarget.None ? Visibility.Visible : Visibility.Collapsed;
        if (_scaleUpDownload is not null)
            return; // the download shows its progress here
        if (_scaleUp == ScaleUpTarget.None)
            ScaleUpInfo.Text = "";
        else if (size is { } photo && ScaleUp.TargetSize(photo.Width, photo.Height, _scaleUp) is { } target)
            ScaleUpInfo.Text = Tr("Saves at {0:N0} × {1:N0} pixels. It runs when you save and can take a few minutes.", target.Width, target.Height);
        else
            ScaleUpInfo.Text = Tr("The photo is already this large, so it keeps its size.");
    }

    /// <summary>About how large the edited photo is (cropped), turned upright; null when not known.</summary>
    private (int Width, int Height)? EditedSize()
    {
        if (ViewerItem is not { } item || item.Photo.Width is not int width || item.Photo.Height is not int height || width <= 0 || height <= 0)
            return null;
        if (item.Photo.Orientation is >= 5 and <= 8)
            (width, height) = (height, width);
        if ((_cropping ? ViewerCanvas.Crop : _appliedCrop) is { Width: > 0, Height: > 0 } crop)
            (width, height) = ((int)Math.Round(width * crop.Width), (int)Math.Round(height * crop.Height));
        return (width, height);
    }

    /// <summary>
    /// The AI models Scale up needs, downloaded after asking if they aren't yet. False when the user said no or the
    /// download failed or was cancelled.
    /// </summary>
    private async Task<bool> EnsureScaleUpModelsAsync()
    {
        var quality = MainViewModel.ScaleUpQuality;
        var size = ViewModel.ScaleUpDownloadSize(quality);
        if (size == 0)
            return true;
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Download AI scaling?"),
            Content = Tr("Scale up draws the photo larger with AI and then draws faces again, checking they still look like the person. It works on this PC, so no photo is sent anywhere.") + " " +
                      Tr("It needs AI models of about {0:N0} MB together, which are downloaded once from GitHub and Amazon and kept in the app's data folder.", size / 1_000_000),
            PrimaryButtonText = Tr("Download"),
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowThemedAsync() != ContentDialogResult.Primary)
            return false;
        using var cancel = new CancellationTokenSource();
        _scaleUpDownload = cancel;
        ScaleUpCancel.Visibility = Visibility.Visible;
        ScaleUpInfo.Text = Tr("Downloading… {0:P0}", 0);
        ShowScaleUp();
        try
        {
            return await ViewModel.DownloadScaleUpModelsAsync(quality, new Progress<double>(p =>
            {
                if (_scaleUpDownload == cancel)
                    ScaleUpInfo.Text = Tr("Downloading… {0:P0}", p);
            }), cancel.Token);
        }
        finally
        {
            _scaleUpDownload = null;
            ScaleUpCancel.Visibility = Visibility.Collapsed;
            ShowScaleUp();
        }
    }

    private void ScaleUpCancel_Click(object sender, RoutedEventArgs e) => _scaleUpDownload?.Cancel();

    /// <summary>
    /// Scale up would take long on this PC: asks whether to go on, perhaps with the faster model. The model to use,
    /// or null to stop saving.
    /// </summary>
    private async Task<UpscaleQuality?> AskSlowScaleUpAsync(SlowUpscaleException slow, UpscaleQuality quality)
    {
        var minutes = Math.Max(1, (int)Math.Round(slow.Estimate.TotalMinutes));
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = Tr("Scale up takes a while"),
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = (slow.OnGraphicsCard
                           ? Tr("Scaling this photo up will take about {0} minutes on this PC.", minutes)
                           : Tr("Scaling this photo up will take about {0} minutes on this PC, as it has no graphics card the AI can use.", minutes))
                       + (quality != UpscaleQuality.Fast
                           ? " " + Tr("The faster AI model takes a fraction of the time and draws a little less detail.")
                           : ""),
            },
            PrimaryButtonText = Tr("Scale up"),
            SecondaryButtonText = quality != UpscaleQuality.Fast ? Tr("Use the faster model") : "",
            CloseButtonText = Tr("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        switch (await dialog.ShowThemedAsync())
        {
            case ContentDialogResult.Primary:
                return quality;
            case ContentDialogResult.Secondary:
                var faster = MainViewModel.FasterQuality(quality);
                if (ViewModel.ScaleUpDownloadSize(faster) > 0
                    && !await ViewModel.DownloadScaleUpModelsAsync(faster, new Progress<double>(p => ScaleUpInfo.Text = Tr("Downloading… {0:P0}", p))))
                    return null;
                ShowScaleUp();
                return faster;
            default:
                return null;
        }
    }
}
