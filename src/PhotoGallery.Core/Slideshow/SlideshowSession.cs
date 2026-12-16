using PhotoGallery.Core.Music;

namespace PhotoGallery.Core.Slideshow;

/// <summary>What a slideshow did after a tick or a key.</summary>
public enum SlideStep
{
    /// <summary>The same slide stays on show.</summary>
    Stay,

    /// <summary>Another slide is to be shown (<see cref="SlideshowSession.Current"/>).</summary>
    Moved,

    /// <summary>The show is over: it ran past its last slide, or was ended.</summary>
    Finished,
}

/// <summary>
/// The running order of a slideshow (AL-3), without any screen: which slide is on show, how long it has been, and
/// what pause, next and back do. The app feeds it the time that passes and the end of each video; a video made
/// from a show later (export) can feed it frame times in the same way, so both run the same show.
/// <para>
/// A photo stays for <see cref="PhotoTime"/>; a video plays to its end (<see cref="VideoEnded"/>), and one that
/// can't be played counts as a photo (<see cref="VideoFailed"/>). Paused, the time stands still; next and back
/// still move and the show stays paused. Back on the first slide shows it again from the start. After the last
/// slide the show is finished.
/// </para>
/// </summary>
public sealed class SlideshowSession
{
    public const int MinSeconds = 1, MaxSeconds = 60, DefaultSeconds = 5;

    /// <summary>The slide changes this much before the beat, so the new photo is up when the beat sounds.</summary>
    public const double BeatLead = 0.04;

    private readonly TimeSpan _plainTime;
    private TimeSpan? _budget;
    private TimeSpan _real, _slideTime;
    private TimeSpan _shown, _stay;
    private bool _videoFailed;
    private double? _dueAt; // song time (seconds) the photo on show is to change at, when it follows the beat
    private int _dueGeneration;

    public SlideshowSession(IReadOnlyList<Slide> slides, TimeSpan photoTime, int startAt = 0)
    {
        if (slides.Count == 0)
            throw new ArgumentException("A slideshow needs at least one slide.", nameof(slides));
        Slides = slides;
        _plainTime = PhotoTimeOf((int)Math.Round(photoTime.TotalSeconds));
        Index = Math.Clamp(startAt, 0, slides.Count - 1);
    }

    /// <summary>The time per photo for a number of seconds from the settings, kept between 1 and 60 seconds.</summary>
    public static TimeSpan PhotoTimeOf(int seconds) => TimeSpan.FromSeconds(Math.Clamp(seconds, MinSeconds, MaxSeconds));

    public IReadOnlyList<Slide> Slides { get; }

    /// <summary>How long the photo on show stays: the time per photo, or in a show that ends with its music the time its turn gets.</summary>
    public TimeSpan PhotoTime => _budget is null ? _plainTime : _slideTime;

    /// <summary>Whether the show is spread over a time (the music's) instead of a fixed time per photo.</summary>
    public bool IsFitted => _budget is not null;

    /// <summary>
    /// Spreads the show over <paramref name="budget"/> (the music's length less any title card): each photo gets what is
    /// left divided by the photos still to come (<see cref="MusicFit.PhotoSeconds"/>), so the show ends with the music
    /// however long loading, holds and skips took. Videos are cut to <see cref="MusicFit.MaxVideo"/> seconds.
    /// </summary>
    public void FitTo(TimeSpan budget)
    {
        _budget = budget;
        _real = TimeSpan.Zero;
        Refit();
    }

    public int Index { get; private set; }

    public Slide Current => Slides[Index];

    /// <summary>
    /// The song playing, when the photos are to change in its rhythm: the change falls on the bar start (or beat)
    /// near the plain time (see <see cref="BeatGrid.Snap"/>). Without it, or while
    /// the song has no usable grid, photos change after the plain time.
    /// </summary>
    public IBeatClock? Beats { get; set; }

    /// <summary>How long the slide on show has really been on show (time that passed while it was not paused; holds don't count).</summary>
    public TimeSpan Stay => _stay;

    /// <summary>How long the slide shown before the last move or the end really stayed: what a video made from the show has to hold it for.</summary>
    public TimeSpan LastStay { get; private set; }

    public bool IsPaused { get; private set; }

    public bool IsFinished { get; private set; }

    /// <summary>Whether the slide on show waits for its video to end rather than for the time per photo.</summary>
    public bool WaitsForVideo => Current.IsVideo && !_videoFailed;

    /// <summary>How far the photo on show is through its time, 0 to 1 (0 for a video playing).</summary>
    public double Progress => WaitsForVideo ? 0 : Math.Clamp(_shown / PhotoTime, 0, 1);

    /// <summary>
    /// How long the photo on show still stays: until its planned change on the beat when the show follows a song's beats,
    /// else until its time is up (more after a long move: see <see cref="Hold"/>). Zero for a video playing. Names on faces
    /// are only drawn when this leaves time to read them (Lasse 2026-12-16: not on a photo shown only briefly).
    /// </summary>
    public TimeSpan Remaining
    {
        get
        {
            if (IsFinished || WaitsForVideo)
                return TimeSpan.Zero;
            var left = (PhotoTime - _shown).TotalSeconds;
            if (_dueAt is { } due && Beats is { Grid: not null, Position: { } position } clock && _dueGeneration == clock.Generation)
                left = Math.Min(left + PhotoTime.TotalSeconds * (BeatGrid.MaxStay - 1), due - position.TotalSeconds);
            return TimeSpan.FromSeconds(Math.Max(0, left));
        }
    }

    /// <summary>Time passed while the slide was on show (e.g. since the last tick).</summary>
    public SlideStep Tick(TimeSpan elapsed)
    {
        if (IsFinished || IsPaused || elapsed <= TimeSpan.Zero)
            return SlideStep.Stay;
        _stay += elapsed;
        if (_budget is not null)
            _real += elapsed;
        if (WaitsForVideo)
        {
            if (_budget is null)
                return SlideStep.Stay;
            _shown += elapsed; // in a show that ends with its music a long video is cut
            return _shown >= TimeSpan.FromSeconds(MusicFit.MaxVideo) ? MoveTo(Index + 1) : SlideStep.Stay;
        }
        _shown += elapsed;
        if (Beats is { Grid: { } grid, Position: { } position } clock)
            return OnBeat(clock, grid, position.TotalSeconds);
        return _shown >= PhotoTime ? MoveTo(Index + 1) : SlideStep.Stay;
    }

    private SlideStep OnBeat(IBeatClock clock, BeatGrid grid, double now)
    {
        var photo = PhotoTime.TotalSeconds;
        var shown = _shown.TotalSeconds;
        if (_dueAt is null || _dueGeneration != clock.Generation)
        {
            // planned once per photo and song: on a bar start if one lies near enough, else on a weaker beat
            _dueAt = grid.Snap(now - shown, photo) - BeatLead;
            _dueGeneration = clock.Generation;
        }
        // the song's clock may stand still (not started, stuck): the photo then changes on the plain time, a little late
        var late = shown >= Math.Max(BeatGrid.MaxStay * photo, photo + grid.MedianGap) + 0.5;
        var early = shown < Math.Max(BeatGrid.MinStay * photo, Math.Min(1.0, photo)) - BeatLead;
        return late || (!early && now >= _dueAt) ? MoveTo(Index + 1) : SlideStep.Stay;
    }

    /// <summary>The video on show played to its end.</summary>
    public SlideStep VideoEnded() => !IsFinished && Current.IsVideo ? MoveTo(Index + 1) : SlideStep.Stay;

    /// <summary>The video on show can't be played: it stays for the time per photo, like a photo.</summary>
    public void VideoFailed()
    {
        if (Current.IsVideo)
            _videoFailed = true;
    }

    /// <summary>
    /// Lets the slide on show stay <paramref name="extra"/> longer, e.g. after a long transition so the photo still
    /// rests for a while once it has settled.
    /// </summary>
    public void Hold(TimeSpan extra)
    {
        if (extra <= TimeSpan.Zero)
            return;
        _shown -= extra;
        _dueAt = null; // planned again from the song's position at the next tick
    }

    public SlideStep Next() => IsFinished ? SlideStep.Stay : MoveTo(Index + 1);

    public SlideStep Back() => IsFinished ? SlideStep.Stay : MoveTo(Math.Max(0, Index - 1));

    public void TogglePause() => IsPaused = !IsPaused && !IsFinished;

    public void Pause() => IsPaused = !IsFinished;

    public void Resume() => IsPaused = false;

    public SlideStep End()
    {
        if (IsFinished)
            return SlideStep.Stay;
        LastStay = _stay;
        IsFinished = true;
        IsPaused = false;
        return SlideStep.Finished;
    }

    private SlideStep MoveTo(int index)
    {
        if (index >= Slides.Count)
            return End();
        LastStay = _stay;
        Index = index;
        _stay = TimeSpan.Zero;
        _shown = TimeSpan.Zero;
        _dueAt = null;
        _videoFailed = false;
        Refit();
        return SlideStep.Moved;
    }

    /// <summary>Works out the time of the slide now on show from what is left of the budget.</summary>
    private void Refit()
    {
        if (_budget is not { } budget)
            return;
        int photos = 0, videos = 0;
        for (var i = Index; i < Slides.Count; i++)
        {
            if (!Slides[i].IsVideo)
                photos++;
            else if (i > Index)
                videos++;
        }
        _slideTime = TimeSpan.FromSeconds(MusicFit.PhotoSeconds((budget - _real).TotalSeconds, Math.Max(photos, 1), videos));
    }
}
