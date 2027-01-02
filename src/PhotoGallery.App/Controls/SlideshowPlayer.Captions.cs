using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using PhotoGallery.Core.Slideshow;
using PhotoGallery.Core.Video;

namespace PhotoGallery.App.Controls;

// The caption at the bottom left (Settings › Slideshow › "Show places and stories"): the place, or what the next story of the
// endless show is about, where the move that led there hasn't said it. Core's CaptionPlanner decides, CaptionTiming says when
// it fades (a video made from the show draws from the same two).
public sealed partial class SlideshowPlayer
{
    /// <summary>Whether the show has captions (Settings › Slideshow); set before <see cref="Play"/>.</summary>
    public bool ShowCaptions { get; set; } = true;

    private CaptionPlanner? _captions;
    private StoryCaption? _caption;
    private DispatcherQueueTimer? _captionHider;

    private void ResetCaptions()
    {
        _captions = ShowCaptions ? new CaptionPlanner(CultureOf(PhotoGallery.Core.Localization.Strings.Language)) : null;
        HideCaption();
    }

    /// <summary>Decides on the caption of the slide that comes on show (once for each, in the order shown).</summary>
    private void PlanCaption(Slide slide, ISlideTransition transition) =>
        _caption = _captions?.Next(slide, transition, introduced: _departure is not null && _recorder.StepCount == 0);

    /// <summary>Shows the caption planned for the slide once it is at rest, and fades it out before the next one comes.</summary>
    private async Task BeginCaptionAsync(ISlideTransition transition, int version)
    {
        try
        {
            if (version != _version || _caption is not { } caption || !await AtRestAsync(version))
                return;
            if (_session is not { IsFinished: false } session)
                return;
            var hold = session.Current.IsVideo ? CaptionTiming.MaxShown + 1 : session.RemainingSeconds();
            if (hold < CaptionTiming.MinShown)
                return;
            // a person's story with time to read a name is introduced by the ring on their face instead
            if (hold >= NameIntros.MinReadSeconds && Stage.ActualHeight >= 64 && !session.Current.IsVideo &&
                StoryFaceOf(session, transition, Stage.ActualWidth / Stage.ActualHeight) is not null)
                return;
            var restAt = _recorder.StepCount > 0 ? Math.Max(transition.Duration.TotalSeconds, _stepClock.Elapsed.TotalSeconds) : 0;
            _recorder.Caption(new StepCaption(caption, restAt, hold));
            CaptionTitle.Text = caption.Title;
            CaptionDetail.Text = caption.Detail ?? "";
            CaptionDetail.Visibility = caption.Detail is null ? Visibility.Collapsed : Visibility.Visible;
            CaptionView.Visibility = Visibility.Visible;
            FadeCaption(1, CaptionTiming.FadeIn);
            _captionHider ??= CreateCaptionHider();
            _captionHider.Interval = TimeSpan.FromSeconds(Math.Max(0.1, CaptionTiming.OutAt(hold)));
            _captionHider.Start();
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow caption: {ex.Message}");
            HideCaption();
        }
    }

    private DispatcherQueueTimer CreateCaptionHider()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.IsRepeating = false;
        timer.Tick += (_, _) => FadeCaption(0, CaptionTiming.FadeOut);
        return timer;
    }

    private void FadeCaption(double opacity, double seconds)
    {
        CaptionView.OpacityTransition = _animations ? new ScalarTransition { Duration = TimeSpan.FromSeconds(seconds) } : null;
        CaptionView.Opacity = opacity;
    }

    /// <summary>Takes the caption away at once (the photo changes, or the show ends).</summary>
    private void HideCaption()
    {
        _captionHider?.Stop();
        CaptionView.OpacityTransition = null;
        CaptionView.Opacity = 0;
        CaptionView.Visibility = Visibility.Collapsed;
    }
}
