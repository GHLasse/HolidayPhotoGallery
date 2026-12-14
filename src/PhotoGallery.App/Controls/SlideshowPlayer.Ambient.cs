using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using PhotoGallery.Core.Slideshow;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.Controls;

/// <summary>
/// The ambient style of the slideshow (DS-2): the light table between photos and now and then a page-turn flight.
/// Core's <see cref="AmbientPlanner"/> picks the move; <see cref="AmbientStage"/> (a WebView2 behind the pictures)
/// draws it, in front of both layers while it runs. The incoming layer is already filled and hidden under it: when
/// the page has settled on the new photo (full screen, exactly where the layer draws it) the layer is shown and the page
/// goes back behind. If the page can't be used the move is a plain dissolve.
/// </summary>
public sealed partial class SlideshowPlayer
{
    private AmbientPlanner? _planner;
    private AmbientStage? _stage;
    private Slide? _prev;
    private int _prevIndex;
    private int _overlayEpoch;

    /// <summary>Longest side of the copy of the shown photos the page gets, in pixels.</summary>
    private const uint StagePhotoSize = 2560, NeighbourSize = 640;

    private void StartAmbient(bool ambient, bool animations)
    {
        _planner = ambient ? new AmbientPlanner() : null;
        _prev = null;
        if (!ambient || !animations)
            return;
        _stage ??= new AmbientStage(AmbientWeb);
        _stage.DeletePhotos(); // leftovers of a show that was cut short
        _ = _stage.InitAsync();
    }

    private void StopAmbient()
    {
        _overlayEpoch++;
        Canvas.SetZIndex(AmbientWeb, 0);
        _planner = null;
        _prev = null;
        if (_stage is { } stage)
        {
            stage.Stop();
            stage.Clear();
            stage.DeletePhotos();
        }
    }

    /// <summary>The move into the slide now current, or the plain dissolve between videos and after a step back.</summary>
    private ISlideTransition ChooseTransition(SlideshowSession session)
    {
        if (_planner is null || _prev is not { } from)
            return SlideTransitions.Between(_animations);
        var transition = _planner.Choose(from, session.Current, session.Index > _prevIndex, _animations);
        session.Hold(AmbientPlanner.ExtraHold(transition, session.PhotoTime));
        return transition;
    }

    private static bool IsAmbientMove(ISlideTransition transition) => transition is LightTableTransition or PageTurnTransition;

    private async Task RunAmbientAsync(ISlideTransition transition, Slide from, Layer outgoing, Layer incoming, SlideshowSession session, int version)
    {
        var stage = _stage!;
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
            _ = LowerOverlayAsync(++_overlayEpoch);
        }

        // A key during the move ends it at once on the new photo.
        _finishTransition = () =>
        {
            stage.Stop();
            HandOver();
        };
        var spec = await BuildSpecAsync(transition, from, session);
        var ready = spec is not null && await stage.PrepareAsync(spec, TimeSpan.FromSeconds(5));
        if (handedOver || version != _version)
        {
            HandOver();
            return;
        }
        if (!ready)
        {
            _finishTransition = null;
            RunTransition(new FadeTransition(SlideTransitions.FadeTime), outgoing, incoming, () =>
            {
                if (!ReferenceEquals(outgoing, _front))
                    ClearLayer(outgoing);
            });
            return;
        }
        _overlayEpoch++;
        Canvas.SetZIndex(AmbientWeb, 5);
        await stage.GoAsync(transition.Duration + TimeSpan.FromSeconds(3));
        HandOver();
    }

    /// <summary>Puts the page back behind the pictures, a moment after the new photo is on screen above it.</summary>
    private async Task LowerOverlayAsync(int epoch)
    {
        await Task.Delay(120);
        if (epoch != _overlayEpoch)
            return; // another move started meanwhile
        Canvas.SetZIndex(AmbientWeb, 0);
        _stage?.Clear();
    }

    private async Task<string?> BuildSpecAsync(ISlideTransition transition, Slide from, SlideshowSession session)
    {
        var stage = _stage!;
        var flight = transition is PageTurnTransition;
        var slides = session.Slides;
        var to = session.Current;
        var photos = new List<Slide> { from, to };
        var behind = flight ? 7 : 0;
        for (var k = 0; k < behind; k++)
            photos.Add(NearPhoto(slides, session.Index - 2 - k, to));
        for (var k = 0; k < 4; k++)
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
        return JsonSerializer.Serialize(new { kind = flight ? "flight" : "table", photos = list });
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
