using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using PhotoGallery.Core.Slideshow;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.Controls;

/// <summary>
/// The ambient style of the slideshow (DS-2): the light table between photos and now and then a page-turn flight.
/// Core's <see cref="AmbientPlanner"/> picks the move; the page moves (flight, trip, page turn) are drawn by an
/// <see cref="AmbientStage"/>, a WebView2 parked beside the screen: the page draws the first moment there exactly as the
/// app shows the outgoing photo, then the view is brought onto the screen and moves. When it has settled on the new photo
/// (full screen, exactly where the layer draws it) the layer is shown under it and the view is taken off the screen again.
/// If the page can't be used the move is a plain dissolve.
/// </summary>
public sealed partial class SlideshowPlayer
{
    private AmbientPlanner? _planner;
    private AmbientOptions _options = AmbientOptions.Default;

    private Func<Slide, Slide, bool>? _sceneCheck;

    /// <summary>The "same scene" test (picture vectors and fingerprints), set by the window once they are loaded; until then only the time between two photos counts.</summary>
    public Func<Slide, Slide, bool>? SceneCheck
    {
        get => _sceneCheck;
        set
        {
            _sceneCheck = value;
            if (_planner is { } planner)
                planner.SceneCheck = value;
        }
    }

    /// <summary>Where the recorded track went between two photos (for the car or boat move); set by the window. Without it the way is an arc.</summary>
    public Func<Slide, Slide, Task<IReadOnlyList<PhotoGallery.Core.Metadata.GeoPosition>>>? TripPath { get; set; }
    private AmbientStage? _stage, _travelStage, _tripStage;
    private static LandMask? s_land;
    private static bool s_landTried;
    private Slide? _prev;
    private int _prevIndex;

    /// <summary>Longest side of the copy of the shown photos the page gets, in pixels.</summary>
    private const uint StagePhotoSize = 2560, NeighbourSize = 640;

    private void StartAmbient(bool ambient, bool animations, IReadOnlyList<Slide> slides, AmbientOptions options, bool chronological = true)
    {
        _options = options;
        _departureId++; // a flight from home of the show before is over
        _pagesInUse++; // pages still loaded from the show before are used again
        _planner = ambient ? new AmbientPlanner(LoadLand(), options: options) { Chronological = chronological } : null;
        _sceneCheck = null; // the one of the show before may not fit these photos
        _prev = null;
        if (!ambient || !animations)
            return;
        _stage ??= new AmbientStage(AddWeb());
        _stage.DeletePhotos(); // leftovers of a show that was cut short
        _ = _stage.StartAsync(); // loaded once, then parked (transparent) over the pictures for the whole show
        // The plane page is only started when the show has a journey in it (two neighbours far apart).
        if (_departure is not null || (options.IsOn(AmbientOptions.Travel) && Enumerable.Range(1, slides.Count - 1).Any(i => AmbientPlanner.IsFar(slides[i - 1], slides[i]))))
        {
            _travelStage ??= new AmbientStage(AddWeb(), "travel", $"travel.html?mode=slide&lang={Uri.EscapeDataString(Language)}");
            _travelStage.DeletePhotos();
            _ = _travelStage.StartAsync();
        }
        // The map page of the trip move (car or boat) likewise only when the show has a short trip in it.
        if (options.IsOn(AmbientOptions.Trip) && Enumerable.Range(1, slides.Count - 1).Any(i => AmbientPlanner.IsShortTrip(slides[i - 1], slides[i])))
        {
            _tripStage ??= new AmbientStage(AddWeb(), "travel", "trip.html");
            _tripStage.DeletePhotos();
            _ = _tripStage.StartAsync();
        }
    }

    // ---- The web pages' memory ----
    // Each page is a browser of its own with a map or globe in it, hundreds of megabytes beside the app's own. They used
    // to stay for the rest of the session once a show had needed them; now they go some minutes after the last show.

    private int _pagesInUse;

    /// <summary>How many of the slideshow's web pages are loaded.</summary>
    public int LoadedPages => new[] { _stage, _travelStage, _tripStage }.Count(s => s is not null);

    /// <summary>
    /// A new view for a page: 1 pixel big while it loads (a collapsed WebView2 does not load its page), then screen-sized and
    /// parked beside the screen (by its margin) except while a move runs: it is not transparent (AmbientStage).
    /// </summary>
    private WebView2 AddWeb()
    {
        var web = new WebView2
        {
            Width = 1,
            Height = 1,
            IsHitTestVisible = false,
            IsTabStop = false,
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Left,
            VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Top,
        };
        Canvas.SetZIndex(web, 5);
        Stage.Children.Insert(LoadedPages, web); // first, so the title card and the controls stay above it
        return web;
    }

    private async void ClosePagesLater()
    {
        var use = ++_pagesInUse;
        if (LoadedPages == 0)
            return;
        await Task.Delay(Core.Housekeeping.MemoryPolicy.KeepModelsFor);
        if (use != _pagesInUse || _session is not null)
            return; // another show has begun
        var closed = LoadedPages;
        foreach (var stage in new[] { _stage, _travelStage, _tripStage })
            stage?.Close(Stage);
        _stage = _travelStage = _tripStage = null;
        App.Trace($"memory: closed {closed} slideshow page(s)");
    }

    /// <summary>The people graph has been worked out: from now on a change to a linked person can be a face to face move.</summary>
    public void SetPersonLinks(PersonLinks links)
    {
        if (_planner is not null)
            _planner.Links = links;
    }

    private void StopAmbient()
    {
        _departureId++;
        _planner = null;
        _prev = null;
        foreach (var stage in new[] { _stage, _travelStage, _tripStage })
        {
            stage?.Stop();
            stage?.Hide();
            stage?.Clear();
            stage?.DeletePhotos();
        }
        _lineThumbs.Clear();
        _faceCrops.Clear();
        ClosePagesLater();
    }

    /// <summary>The move into the slide now current, or the plain dissolve between videos and after a step back.</summary>
    private ISlideTransition ChooseTransition(SlideshowSession session)
    {
        if (_planner is null || _prev is not { } from)
            return _options.Plain(_animations);
        var transition = _planner.Choose(from, session.Current, session.Index > _prevIndex, _animations, NeighboursOf(session));
        App.Trace($"ambient choice: {transition.Key} (taken {from.Taken:yyyy-MM-dd HH:mm} -> {session.Current.Taken:yyyy-MM-dd HH:mm})");
        // A move is like a photo display: it starts on a beat (the photo just changed on one) and ends on one, so it
        // runs a little faster or slower than designed, within its own limits.
        if (transition is IStretchableMove move && _music is { Grid: { } grid, Position: { } position })
        {
            var length = MoveTiming.Fit(move, grid, position.TotalSeconds);
            App.Trace($"ambient move on the beat: {transition.Key} {move.NaturalDuration.TotalSeconds:0.0} s -> {length.TotalSeconds:0.0} s");
        }
        // The photo's own time starts once the move has settled; it then rests at least a while (longer when it carries names).
        if (IsAmbientMove(transition))
        {
            _moveToken = session.BeginMove();
            _moveMinRest = NamesPlannedFor(session, transition) ? TimeSpan.FromSeconds(NameIntros.MinReadSeconds + 0.5) : AmbientPlanner.MinRest;
        }
        return transition;
    }

    // The light table, the washing line, face to face and the photo pile are drawn natively (ShowCurrentAsync takes them before this is asked); the others by a page.
    private static bool IsAmbientMove(ISlideTransition transition) => transition is LightTableTransition or PageTurnTransition or WashingLineTransition or FaceToFaceTransition or PhotoPileTransition or TravelTransition or TripTransition;

    /// <summary>The moves drawn natively start running and are not waited for: the photo's rest counts from when they end.</summary>
    private static bool StartsRunning(ISlideTransition transition) => transition is LightTableTransition or WashingLineTransition or FaceToFaceTransition or PhotoPileTransition;

    private int _moveToken;
    private TimeSpan _moveMinRest;

    private const int NeighboursEachSide = 8;

    /// <summary>Photos (no videos) before the slide moved from and after the one moved to: the washing line hangs three of each too, the photo pile lies them in the pile.</summary>
    private AmbientPlanner.Neighbours NeighboursOf(SlideshowSession session)
    {
        var slides = session.Slides;
        var before = new List<Slide>();
        for (var i = _prevIndex - 1; i >= 0 && before.Count < NeighboursEachSide; i--)
        {
            if (!slides[i].IsVideo)
                before.Insert(0, slides[i]);
        }
        var after = new List<Slide>();
        for (var i = session.Index + 1; i < slides.Count && after.Count < NeighboursEachSide; i++)
        {
            if (!slides[i].IsVideo)
                after.Add(slides[i]);
        }
        return new AmbientPlanner.Neighbours(before, after, slides);
    }

    private AmbientStage? StageFor(ISlideTransition transition) => transition switch
    {
        TravelTransition => _travelStage,
        TripTransition => _tripStage,
        _ => _stage,
    };

    /// <summary>The world map's land (Assets/travel/land.json), read once: it tells a ferry crossing from a drive.</summary>
    private static LandMask? LoadLand()
    {
        if (s_landTried)
            return s_land;
        s_landTried = true;
        try
        {
            using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Assets", "travel", "land.json"));
            s_land = LandMask.FromGeoJson(stream);
        }
        catch (Exception ex)
        {
            App.Trace("ambient land map: " + ex.Message);
        }
        return s_land;
    }

    private async Task RunAmbientAsync(ISlideTransition transition, Slide from, Layer outgoing, Layer incoming, SlideshowSession session, int version)
    {
        var stage = StageFor(transition)!;
        stage.BeginMove();
        var handedOver = false;
        void HandOver()
        {
            if (handedOver)
                return;
            handedOver = true;
            _finishTransition = null;
            Canvas.SetZIndex(outgoing.Root, 1);
            Canvas.SetZIndex(incoming.Root, 2);
            SetFrame(incoming.Root, LayerFrame.Shown, stop: true);
            SetFrame(outgoing.Root, LayerFrame.Hidden, stop: true);
            if (!ReferenceEquals(outgoing, _front))
                ClearLayer(outgoing);
            stage.Finish(); // once the new photo is drawn under it, the view (same picture) is moved off the screen
        }

        // A key during the move ends it at once on the new photo.
        _finishTransition = () =>
        {
            stage.Stop();
            HandOver();
        };
        var spec = await BuildSpecAsync(transition, from, session, stage);
        App.Trace($"ambient move {transition.Key}: spec {(spec is null ? "missing" : "made")}");
        if (spec is not null && !handedOver)
        {
            // The view covers the XAML while it runs: the new photo has to be drawn by the GPU before that (almost
            // invisibly, before the view comes), or it takes a moment after the view leaves and the screen stays empty meanwhile.
            incoming.Root.Opacity = 0.02;
            await Task.Delay(250);
        }
        // The page draws the first moment beside the screen, exactly as the app shows the photo; only then is it brought on.
        var ready = spec is not null && !handedOver && await stage.PrepareAsync(spec, TimeSpan.FromSeconds(transition is TripTransition ? 9 : 5));
        if (handedOver || version != _version)
        {
            HandOver();
            return;
        }
        App.Trace($"ambient move {transition.Key}: page {(ready ? "ready" : "not ready")}");
        if (!ready)
        {
            stage.Clear(); // parked and empty again (a late answer of the page is never seen)
            _finishTransition = null;
            RunTransition(new FadeTransition(SlideTransitions.FadeTime), outgoing, incoming, () =>
            {
                if (!ReferenceEquals(outgoing, _front))
                    ClearLayer(outgoing);
            });
            return;
        }
        await stage.ShowAsync();
        if (handedOver || version != _version)
        {
            HandOver();
            return;
        }
        var finished = await stage.GoAsync(transition.Duration + TimeSpan.FromSeconds(3));
        App.Trace($"ambient move {transition.Key}: {(finished ? "settled" : "stopped or timed out")}");
        HandOver();
    }

    // ---- The flight from home at the start of a trip show (Settings › Slideshow "Start from home") ----

    private TravelTransition? _departure;
    private bool _departing;
    private int _departureId;

    /// <summary>
    /// Flies from home to the first photo, which the app already shows: the globe fades in over it, the plane flies, and the
    /// photo grows out of its pin. The show waits (no photo time passes) until it is over; a key skips it.
    /// </summary>
    private void StartDeparture()
    {
        var move = _departure;
        _departure = null;
        if (move is null || _session is null || _travelStage is not { } stage)
            return;
        _departing = true;
        _ = RunDepartureAsync(move, stage, _departureId);
    }

    private async Task RunDepartureAsync(TravelTransition move, AmbientStage stage, int id)
    {
        var skipped = false;
        var shownOn = false;
        Action ours = () =>
        {
            skipped = true;
            stage.Stop();
            if (!shownOn)
                _departing = false; // not on the screen yet: the show goes on at once
        };
        _finishTransition = ours;
        try
        {
            for (var waited = 0; waited < 200 && _loading && id == _departureId; waited++)
                await Task.Delay(50); // the first photo is drawn under the globe's page
            await stage.InitAsync();
            if (id != _departureId || skipped || _session is not { } session || !stage.IsReady)
                return;
            stage.BeginMove();
            var url = await stage.PhotoUrlAsync(session.Current.Path, Math.Min(_maxSize, StagePhotoSize));
            if (url is null || id != _departureId || skipped)
                return;
            var spec = JsonSerializer.Serialize(new
            {
                seconds = move.NaturalDuration.TotalSeconds,
                from = new { lat = move.From.Latitude, lon = move.From.Longitude, name = move.From.Name ?? "" },
                to = new { lat = move.To.Latitude, lon = move.To.Longitude, name = move.To.Name ?? "" },
                theme = MainWindow.TravelTheme(),
                photos = new object?[] { null, new { url } }, // no photo to leave: the flight starts at home
            });
            var ready = await stage.PrepareAsync(spec, TimeSpan.FromSeconds(6));
            App.Trace($"departure from home: page {(ready ? "ready" : "not ready")}");
            if (!ready || id != _departureId || skipped)
            {
                stage.Clear();
                return;
            }
            await stage.ShowAsync();
            shownOn = true;
            _recorder.Departure(move); // a saved video shows the whole flight (also when a key cut it short here)
            if (id == _departureId && !skipped)
            {
                var finished = await stage.GoAsync(TimeSpan.FromSeconds(Departure.Seconds(move) + 3));
                App.Trace($"departure from home: {(finished ? "settled" : "stopped or timed out")}");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            App.Trace($"departure from home failed: {ex.Message}");
        }
        finally
        {
            if (id == _departureId)
            {
                _departing = false;
                if (ReferenceEquals(_finishTransition, ours))
                    _finishTransition = null;
                if (shownOn)
                    stage.Finish(); // the photo is under the page already (the same picture)
            }
        }
    }

    private async Task<string?> BuildSpecAsync(ISlideTransition transition, Slide from, SlideshowSession session, AmbientStage stage)
    {
        if (transition is TravelTransition travel)
        {
            var pair = new[] { from, session.Current };
            var files = await Task.WhenAll(pair.Select(p => stage.PhotoUrlAsync(p.Path, Math.Min(_maxSize, StagePhotoSize))));
            if (files[0] is null || files[1] is null)
                return null;
            return JsonSerializer.Serialize(new
            {
                seconds = travel.Duration.TotalSeconds,
                from = new { lat = travel.From.Latitude, lon = travel.From.Longitude, name = travel.From.Name ?? "" },
                to = new { lat = travel.To.Latitude, lon = travel.To.Longitude, name = travel.To.Name ?? "" },
                theme = MainWindow.TravelTheme(),
                photos = files.Select(url => new { url }),
            });
        }
        if (transition is TripTransition trip)
        {
            var pair = new[] { from, session.Current };
            var files = await Task.WhenAll(pair.Select(p => stage.PhotoUrlAsync(p.Path, Math.Min(_maxSize, StagePhotoSize))));
            if (files[0] is null || files[1] is null)
                return null;
            IReadOnlyList<PhotoGallery.Core.Metadata.GeoPosition> path = [];
            try
            {
                path = TripPath is { } findPath ? await findPath(from, session.Current) : [];
            }
            catch (Exception ex)
            {
                App.Trace($"trip path: {ex.Message}");
            }
            return JsonSerializer.Serialize(new
            {
                seconds = trip.Duration.TotalSeconds,
                vehicle = trip.Vehicle == TripVehicle.Boat ? "boat" : "car",
                path = path.Select(p => new[] { p.Latitude, p.Longitude }),
                from = new { lat = trip.From.Latitude, lon = trip.From.Longitude, name = trip.From.Name ?? "" },
                to = new { lat = trip.To.Latitude, lon = trip.To.Longitude, name = trip.To.Name ?? "" },
                theme = MainWindow.TravelTheme(),
                photos = files.Select(url => new { url }),
            });
        }
        var flight = transition is PageTurnTransition;
        var slides = session.Slides;
        var to = session.Current;
        var photos = new List<Slide> { from, to };
        var behind = flight ? 7 : 0;
        for (var k = 0; k < behind; k++)
            photos.Add(NearPhoto(slides, session.Index - 2 - k, to));
        for (var k = 0; k < (flight ? 7 : 4); k++)
            photos.Add(NearPhoto(slides, session.Index + 1 + k, to));
        var size = Math.Min(_maxSize, StagePhotoSize);
        var urls = await Task.WhenAll(photos.Select((p, i) => stage.PhotoUrlAsync(p.Path, i < 2 ? size : NeighbourSize)));
        if (urls[0] is null || urls[1] is null)
            return null;
        var culture = CultureOf(Language);
        var list = photos.Select((p, i) => new
        {
            url = urls[i] ?? urls[1],
            date = p.Taken?.ToString("d MMMM", culture) ?? "",
        });
        return JsonSerializer.Serialize(new { kind = flight ? "flight" : "table", theme = MainWindow.AmbientTheme(), photos = list });
    }

    /// <summary>The photo (not a video) at an index, wrapping round the ends; the slide itself when there is none.</summary>
    private static Slide NearPhoto(IReadOnlyList<Slide> slides, int index, Slide fallback)
    {
        for (var step = 0; step < slides.Count; step++)
        {
            var slide = slides[((index + step) % slides.Count + slides.Count) % slides.Count];
            if (!slide.IsVideo)
                return slide;
        }
        return fallback;
    }

    private static CultureInfo CultureOf(string code)
    {
        try
        {
            return CultureInfo.GetCultureInfo(code);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.CurrentCulture;
        }
    }
}
