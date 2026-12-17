using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoGallery.App.Video;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Library;
using PhotoGallery.Core.Video;
using Windows.Storage.Pickers;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App;

/// <summary>
/// "Save as video" from the end card of a slideshow: asks for the size and the music, then for the file, and makes the
/// MP4 as the app's background job (progress "Saving video: x of y" in the progress details, Stop cancels).
/// </summary>
public sealed partial class MainWindow
{
    private async Task SaveSlideshowVideoAsync(ShowScript script)
    {
        try
        {
            var hd = new RadioButton { Content = Tr("HD (1920 × 1080, 60 frames per second)"), IsChecked = true, GroupName = "videosize" };
            var fourK = new RadioButton { Content = Tr("4K (3840 × 2160, 60 frames per second)"), GroupName = "videosize" };
            var mobile = new RadioButton { Content = Tr("Mobile version (1080 × 1920, upright, 30 frames per second)"), GroupName = "videosize" };
            var music = new CheckBox { Content = Tr("With the music"), IsChecked = true, Visibility = script.HasMusic ? Visibility.Visible : Visibility.Collapsed };
            var hasNames = script.Steps.Any(step => step.Names is not null);
            var names = new CheckBox { Content = Tr("Show names"), IsChecked = true, Visibility = hasNames ? Visibility.Visible : Visibility.Collapsed };
            var minutes = Math.Max(1, (int)Math.Round(script.Length.TotalMinutes));
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(new TextBlock { Text = Tr("The video is as long as the show was: about {0} min. 4K takes the longest to make.", minutes), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(hd);
            panel.Children.Add(fourK);
            panel.Children.Add(mobile);
            panel.Children.Add(music);
            panel.Children.Add(names);
            mobile.Checked += (_, _) => names.IsEnabled = false;
            hd.Checked += (_, _) => names.IsEnabled = true;
            fourK.Checked += (_, _) => names.IsEnabled = true;
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = Tr("Save as video"),
                Content = panel,
                PrimaryButtonText = Tr("Save…"),
                CloseButtonText = Tr("Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowThemedAsync() != ContentDialogResult.Primary)
                return;
            var format = mobile.IsChecked == true ? VideoFormat.Mobile : fourK.IsChecked == true ? VideoFormat.FourK : VideoFormat.Hd;
            var withMusic = music.IsChecked == true;
            // The names were laid out for the screen of the live show; the upright video has other proportions, so it goes without them.
            if (hasNames && (names.IsChecked != true || format == VideoFormat.Mobile))
                script = script.WithoutNames();

            var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.VideosLibrary, SuggestedFileName = SafeFileName(script.Title?.Title ?? Tr("Slideshow")) };
            picker.FileTypeChoices.Add("MP4", [".mp4"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
            var file = await picker.PickSaveFileAsync();
            if (file is null)
                return;

            // The page moves (page turn, flight, trip) are drawn by web pages that sit beside the window while the video is made.
            var pages = script.Steps.Any(step => ShowRenderer.PageKeys.Contains(step.Transition.Key))
                ? new PageMoves(DispatcherQueue, Root, script, format, MoveCulture(), (a, b) => ViewModel.TripPathAsync(a.Taken, b.Taken))
                : null;
            var export = new ShowVideoExport(script, format, withMusic, new PhotoGallery.App.Video.MoveStyle(TableColours, LineColours, MoveCulture(), () => (FaceBackground(), FaceAccent())), pages);
            var photos = script.Steps.Count;
            var stopwatch = Stopwatch.StartNew();
            var ran = await ViewModel.RunJobAsync(async (report, cancel) =>
            {
                report(ProgressLabel.Of(Tr("Making the video from the photos"), 1, photos));
                var progress = new Progress<int>(frame => report(ProgressLabel.Of(Tr("Making the video from the photos"), Math.Min(photos, export.SlideAt(Math.Max(0, frame - 1))), photos)));
                try
                {
                    await export.SaveAsync(file.Path, progress, cancel);
                    var path = file.Path;
                    if (export.SongsMissing > 0)
                        ViewModel.Warn(Tr("The video is saved, but the music could not be added: Windows could not read {0} of the songs.", export.SongsMissing));
                    else if (export.HasMusic && export.SoundTracksInFile == 0)
                        ViewModel.Warn(Tr("The video is saved without sound ({0} s of music were given to the encoder). Please tell us this number.", (int)export.SoundSeconds));
                    else
                        ViewModel.Offer(Tr("The video is saved ({0} min to make).", Math.Max(1, (int)Math.Round(stopwatch.Elapsed.TotalMinutes))), (NoticeAction[])
                    [
                        new NoticeAction(Tr("Play"), () => { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); return Task.CompletedTask; }),
                        new NoticeAction(Tr("Show in File Explorer"), () => { Process.Start("explorer.exe", $"/select,\"{path}\""); return Task.CompletedTask; }),
                    ]);
                }
                catch (OperationCanceledException)
                {
                    ViewModel.Inform(Tr("Saving the video was stopped."));
                }
                finally
                {
                    pages?.Dispose();
                }
            });
            _ = ran;
        }
        catch (Exception ex)
        {
            App.Trace("save slideshow video: " + ex);
            ViewModel.Warn(Tr("The video could not be saved: {0}", ex.Message));
        }
    }

    private static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => bad.Contains(c) ? ' ' : c).ToArray()).Trim();
        return clean.Length == 0 ? "Slideshow" : clean;
    }

    /// <summary>The language of the dates written on a drawn move (the washing line's prints).</summary>
    private static System.Globalization.CultureInfo MoveCulture()
    {
        try
        {
            return System.Globalization.CultureInfo.GetCultureInfo(Language);
        }
        catch (System.Globalization.CultureNotFoundException)
        {
            return System.Globalization.CultureInfo.CurrentCulture;
        }
    }
}
