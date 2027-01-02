using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using PhotoGallery.App.ViewModels;
using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.App;

/// <summary>
/// Slideshows (AL-3): the play button on an album tile, in the header of an open album or the photos found, and
/// the selection (F12, the right-click menu, Ctrl+K). The show runs full screen in <see cref="Controls.SlideshowPlayer"/>;
/// afterwards the window goes back to how it was, with the last photo shown selected in the grid.
/// </summary>
public sealed partial class MainWindow
{
    // Whether the show made the window full screen (and so takes it back out at the end).
    private bool _slideshowMadeFullScreen;
    private Action? _replaySlideshow;
    private bool _replayPending;
    private PhotoGallery.Core.Video.ShowScript? _videoPending;

    private bool IsSlideshowOn => SlideshowLayer.Visibility == Visibility.Visible;

    /// <summary>Plays the selection when two or more photos are selected, else every photo listed.</summary>
    private void PlaySlideshow()
    {
        var selected = SelectedPhotos;
        var items = selected.Count > 1
            ? ViewModel.Photos.Where(new HashSet<PhotoItemViewModel>(selected).Contains).ToList() // in the grid's order
            : ViewModel.Photos.ToList();
        StartSlideshow(ViewModel.SlidesOf(items), titleName: ViewModel.CurrentShowName(), titleCard: true);
    }

    private async Task PlayAlbumAsync(AlbumViewModel album)
    {
        try
        {
            StartSlideshow(await ViewModel.AlbumSlidesAsync(album.Folder), titleName: album.Name, titleCover: album.Album.CoverPath);
        }
        catch (Exception ex)
        {
            App.Trace($"album slideshow: {ex.Message}");
            ViewModel.Warn(ex.Message);
        }
    }

    private void StartSlideshow(IReadOnlyList<Slide> slides, int startAt = 0, string? titleName = null, string? titleCover = null, bool titleCard = false, bool chronological = true, bool fitToMusic = true)
    {
        if (IsSlideshowOn)
            return;
        if (slides.Count == 0)
        {
            ViewModel.Inform(ViewModel.NoSlidesText);
            return;
        }
        if (IsViewerOpen)
            CloseViewer();
        _replaySlideshow = () => StartSlideshow(slides, startAt, titleName, titleCover, titleCard, chronological, fitToMusic);
        _slideshowMadeFullScreen = !IsFullScreen;
        if (_slideshowMadeFullScreen)
            EnterFullScreen(); // the app's own full screen: no line at the top (Lasse 2026-12-16)
        Native.KeepScreenOn.Set(true);
        var plan = ViewModel.MusicFor(slides);
        // The opening card: for an album, a folder, the photos listed or a Discover shelf (its name, else the photos' tags).
        var wantsCard = ViewModel.SlideshowTitleCard && (titleCard || titleName is not null || titleCover is not null);
        // The show ends with the song: songs are taken until they last as long as the photos want (not endless shows, not from the middle).
        // A trip show may start with the flight from home to its first photo (Settings › Slideshow).
        var departure = ViewModel.SlideshowFromHome && ViewModel.SlideshowLightTable && s_animations
            ? Departure.Plan(ViewModel.SlideshowHome(), slides, startAt, chronological) : null;
        var fit = fitToMusic && startAt == 0 && ViewModel.SlideshowEndWithMusic && plan.Tracks.Count > 0
            ? MusicFit.Fit(slides, plan, plan.Reason == MusicReason.Picked || plan.OpensByName, wantsCard && !slides[0].IsVideo, Departure.Seconds(departure))
            : null;
        var suggested = plan.First; // the length fit may put another song first
        var allSongs = plan.Tracks;
        if (fit is { HasMusic: true })
            plan = new MusicPlan(fit.Songs, plan.Reason);
        ViewModel.RememberOpener(plan);
        var music = plan.Tracks.Count > 0
            ? new SlideshowMusic(plan, ViewModel.MusicSource, ViewModel.SlideshowMusicVolume, s_animations, ViewModel.MusicBeats, ViewModel.MusicLoudness) { PlayOnce = fit is { HasMusic: true }, All = allSongs }
            : null;
        var card = wantsCard ? TitleCards.Build(slides, titleName, titleCover, plan.Tracks.Count > 0 ? plan.Tracks[0] : null) : null;
        SlideshowLayer.ShowNames = ViewModel.SlideshowNames;
        SlideshowLayer.ShowCaptions = ViewModel.SlideshowCaptions;
        SlideshowLayer.TripPath = (a, b) => ViewModel.TripPathAsync(a.Taken, b.Taken);
        SlideshowLayer.Play(slides, ViewModel.SlideshowPhotoTime, s_animations, startAt, ViewModel.SlideshowLightTable, music, card, ViewModel.SlideshowMoves, chronological, fit is { HasMusic: true } ? fit.SongSeconds : null, departure);
        SlideshowLayer.ShowWhy(ViewModel.WhySongText(plan, slides, suggested, fit?.TargetSeconds));
        if (ViewModel.SlideshowLightTable && s_animations)
        {
            _ = LoadPersonLinksAsync(slides);
            _ = LoadSceneCheckAsync();
        }
    }

    /// <summary>
    /// Works out (in the background, or takes the cached) who appears together, once for the show, when at least two
    /// slides have a named face: the face to face move needs it to tell linked people.
    /// </summary>
    private async Task LoadPersonLinksAsync(IReadOnlyList<Slide> slides)
    {
        if (slides.Count(s => s.Faces is { Count: > 0 }) < 2)
            return;
        try
        {
            var graph = await ViewModel.PeopleGraphAsync();
            if (IsSlideshowOn)
                SlideshowLayer.SetPersonLinks(new PersonLinks(graph));
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow people links: {ex.Message}");
        }
    }

    private void Slideshow_Ended(string? lastPath)
    {
        Native.KeepScreenOn.Set(false);
        if (_slideshowMadeFullScreen)
            LeaveFullScreen();
        _slideshowMadeFullScreen = false;
        if (_replayPending)
        {
            _replayPending = false;
            _replaySlideshow?.Invoke(); // "Play again" on the end card
            return;
        }
        if (_videoPending is { } script)
        {
            _videoPending = null;
            _ = SaveSlideshowVideoAsync(script); // "Save as video" on the end card, once the window is back as it was
        }
        if (_workspace == Workspace.Discover)
        {
            ResumeDiscoverHero(); // back on the Discover page, where the show started
            return;
        }
        // Back where the show ended: the last photo shown is selected, when it is in the grid.
        if (lastPath is not null && !ViewModel.IsAlbumView &&
            ViewModel.Photos.FirstOrDefault(p => string.Equals(p.Path, lastPath, StringComparison.OrdinalIgnoreCase)) is { } item)
        {
            PhotoGrid.SelectedItem = item;
            PhotoGrid.ScrollIntoView(item);
        }
        PhotoGrid.Focus(FocusState.Programmatic);
    }

    private void PlaySlideshow_Click(object sender, RoutedEventArgs e) => PlaySlideshow();

    private async void PlayAlbum_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AlbumViewModel album)
            await PlayAlbumAsync(album);
    }

    /// <summary>Loads the picture vectors for the "same scene" test in the background; the show runs on time alone until they are there.</summary>
    private async Task LoadSceneCheckAsync()
    {
        try
        {
            SlideshowLayer.SceneCheck = await ViewModel.SceneCheckAsync();
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow scene check: {ex.Message}");
        }
    }
}
