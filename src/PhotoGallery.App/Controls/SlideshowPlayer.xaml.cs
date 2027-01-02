using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PhotoGallery.App.Imaging;
using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;
using PhotoGallery.Core.Video;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.System;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.Controls;

/// <summary>
/// The full screen slideshow (AL-3). The running order (time per photo, pause, next, back, videos to their end) is
/// Core's <see cref="SlideshowSession"/>; the changes between slides are Core's <see cref="ISlideTransition"/>s,
/// played here as GPU animations on two layers that take turns. Later shows (the Discover page's ambient mode,
/// story transitions, a video made from a show) reuse both, so this control only draws what they describe.
/// <para>
/// Keys: Space (or K) pauses and plays, Right/Page Down/D next, Left/Page Up/A back, Esc ends the show. They come in
/// as keyboard accelerators as well as through PreviewKeyDown, like in the compare view, so they work wherever the
/// focus ends up.
/// </para>
/// </summary>
public sealed partial class SlideshowPlayer : UserControl
{
    private sealed class Layer(Grid root, Image image, MediaPlayerElement video, TextBlock error)
    {
        public Grid Root { get; } = root;
        public Image Image { get; } = image;
        public MediaPlayerElement Video { get; } = video;
        public TextBlock Error { get; } = error;
        public Microsoft.UI.Xaml.Shapes.Rectangle Frame { get; init; } = null!;
        public MediaPlayer Player { get; } = new() { AutoPlay = false, IsLoopingEnabled = false };

        /// <summary>The show version the layer was filled for; events from an older fill are ignored.</summary>
        public int Version { get; set; }
    }

    private readonly Layer _a, _b;
    private Layer? _front;
    private SlideshowSession? _session;
    private bool _animations = true;
    private int _version;
    private uint _maxSize = 1920;
    private readonly Dictionary<string, Task<ImageSource>> _decoded = new(StringComparer.OrdinalIgnoreCase);
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _ticker;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _barHider;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _transitionEnd;
    private readonly Stopwatch _clock = new();
    private TimeSpan _lastTick;
    private bool _loading;
    private bool _pointerOnBar;
    private Action? _finishTransition;
    private readonly List<(UIElement Element, CompositionAnimation Animation)> _running = [];
    private VirtualKey? _keyHandledByPreview;

    public SlideshowPlayer()
    {
        InitializeComponent();
        _a = new Layer(LayerA, ImageA, VideoA, ErrorA) { Frame = FrameA };
        _b = new Layer(LayerB, ImageB, VideoB, ErrorB) { Frame = FrameB };
        foreach (var layer in new[] { _a, _b })
        {
            layer.Video.SetMediaPlayer(layer.Player);
            var l = layer;
            layer.Player.MediaEnded += (_, _) => OnUi(l, () => Apply(_session?.VideoEnded() ?? SlideStep.Stay));
            layer.Player.MediaFailed += (_, args) => OnUi(l, () => ShowVideoFailed(l, args.ErrorMessage));
        }
        var queue = DispatcherQueue;
        _ticker = queue.CreateTimer();
        _ticker.Interval = TimeSpan.FromMilliseconds(100);
        _ticker.Tick += (_, _) => Tick();
        _barHider = queue.CreateTimer();
        _barHider.Interval = TimeSpan.FromSeconds(3);
        _barHider.IsRepeating = false;
        _barHider.Tick += (_, _) => ShowBar(false);
        _transitionEnd = queue.CreateTimer();
        _transitionEnd.IsRepeating = false;
        _transitionEnd.Tick += (_, _) => _finishTransition?.Invoke();
        AddKeyAccelerators();
    }

    /// <summary>The show ended (Esc, the close button, or past the last slide), with the path of the last slide shown.</summary>
    public event Action<string?>? Ended;

    private ShowRecorder _recorder = new();
    private TitleCard? _recordedCard;

    /// <summary>
    /// The show as it was played so far (slides, moves, holds, title card, songs), for saving it as a video. The songs are
    /// the show's songs in order, as many as the show is long.
    /// </summary>
    public ShowScript RecordedScript()
    {
        var script = _recorder.Finish();
        if (_music is not { } music || script.Steps.Count == 0)
            return script;
        var songs = music.Songs();
        var recorder = new ShowRecorder();
        foreach (var step in script.Steps)
        {
            recorder.Step(step.Slide, step.Transition, step.Hold);
            if (step.Names is { } names)
                recorder.Names(names);
            if (step.Caption is { } caption)
                recorder.Caption(caption);
        }
        if (_recordedCard is { } card)
            recorder.Title(card, script.TitleLength);
        if (script.Departure is { } flight)
            recorder.Departure(flight.Move);
        foreach (var song in ShowRecorder.LaySongs(songs, script.Length, music.PlayOnce, reserve: music.Reserve()))
            recorder.Song(song.Song, song.Path, song.Length);
        return recorder.Finish();
    }

    /// <summary>Whether a show that has run through waits on the end card (Save as video, Play again, Close) instead of closing.</summary>
    public bool EndCardEnabled { get; set; } = true;

    /// <summary>Save as video was chosen on the end card; the show closes right after, with the show as it was played.</summary>
    public event Action<ShowScript>? SaveVideoRequested;

    /// <summary>Play again was chosen on the end card; the show closes right after.</summary>
    public event Action? PlayAgainRequested;

    private bool _endCardUp, _ending;
    private ShowScript? _endScript;

    public bool IsPlaying => _session is { IsFinished: false };

    /// <summary>
    /// Starts a show of <paramref name="slides"/>; the window should already be full screen.
    /// <paramref name="animations"/> is Windows' "Animation effects": off, slides change without fading.
    /// </summary>
    public void Play(IReadOnlyList<Slide> slides, TimeSpan photoTime, bool animations, int startAt = 0, bool ambient = false,
                     SlideshowMusic? music = null, TitleCard? card = null, AmbientOptions? options = null, bool chronological = true, double? musicSeconds = null,
                     TravelTransition? departure = null)
    {
        if (slides.Count == 0)
            return;
        StopEverything();
        _session = new SlideshowSession(slides, photoTime, startAt);
        _recorder = new ShowRecorder();
        _recordedCard = null;
        _ending = false;
        ResetNames();
        ResetCaptions();
        var titleShown = card is not null && startAt == 0 && !slides[0].IsVideo;
        if (musicSeconds is > 0) // the show ends with the song: the title card's time is part of it
            _session.FitTo(TimeSpan.FromSeconds(Math.Max(musicSeconds.Value - (titleShown ? MusicFit.TitleSeconds : 0) - Departure.Seconds(departure), MusicFit.MinPhoto)));
        _animations = animations;
        _departing = false;
        _departure = ambient && animations ? departure : null; // before StartAmbient: the flight needs the globe page
        StartAmbient(ambient, animations, slides, options ?? AmbientOptions.Default, chronological);
        StartMusic(music, slides[Math.Clamp(startAt, 0, slides.Count - 1)].IsVideo, titleShown);
        ControlBar.OpacityTransition = animations ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(250) } : null;
        UpdatePauseButton();
        Visibility = Visibility.Visible;
        Focus(FocusState.Programmatic);
        App.Trace($"slideshow: {slides.Count} slides, {_session.PhotoTime.TotalSeconds:0.0} s each{(_session.IsFitted ? " (fitted to the music)" : "")}");
        _clock.Restart();
        _lastTick = TimeSpan.Zero;
        _ticker.Start();
        _ = ShowCurrentAsync(SlideTransitions.Opening(animations));
        if (card is not null && startAt == 0 && !slides[0].IsVideo) // a video would play its sound under the card
            {
                _recordedCard = card;
                _recorder.Title(card, TimeSpan.FromSeconds(MusicFit.TitleSeconds));
                _ = ShowTitleAsync(card);
            }
        else
            StartDeparture();
        ShowBar(true); // a moment, so the controls can be found; it hides after a few seconds
    }

    /// <summary>Ends the show, fading out to black.</summary>
    public void End()
    {
        _ending = true;
        if (_endCardUp)
            _ = CloseAsync();
        else
            Apply(_session?.End() ?? SlideStep.Stay);
    }

    private void Tick()
    {
        var now = _clock.Elapsed;
        var elapsed = now - _lastTick;
        _lastTick = now;
        if (_titleLeft > TimeSpan.Zero)
        {
            _titleLeft -= elapsed; // the card holds the show: the first photo's time starts when it is gone
            if (_titleLeft <= TimeSpan.Zero)
                HideTitle();
            return;
        }
        if (_session is null || _loading || _departing)
            return; // a photo still being decoded doesn't lose its time
        Apply(_session.Tick(elapsed));
    }

    private void Apply(SlideStep step)
    {
        switch (step)
        {
            case SlideStep.Moved:
                UpdateCount();
                _music?.SetDucked(_session?.Current.IsVideo ?? false);
                _ = ShowCurrentAsync(_session is { } moved ? ChooseTransition(moved) : _options.Plain(_animations));
                break;
            case SlideStep.Finished:
                if (_session is { } over)
                    _recorder.CloseStep(over.LastStay);
                if (_ending || !EndCardEnabled || _recorder.StepCount == 0)
                    _ = CloseAsync();
                else
                    ShowEndCard();
                break;
        }
    }

    private async Task ShowCurrentAsync(ISlideTransition transition)
    {
        ClearNames(); // the names of the photo before go with it
        HideCaption();
        var token = _moveToken;
        var minRest = _moveMinRest;
        _moveToken = 0;
        var show = ShowCurrentCoreAsync(transition);
        var version = _version; // set by the call above before its first wait
        try
        {
            await show;
        }
        finally
        {
            if (token != 0)
                _session?.MoveSettled(token, transition.Duration, minRest, StartsRunning(transition) ? transition.Duration : TimeSpan.Zero); // loading and flying did not count as the photo's time
        }
        _ = BeginCaptionAsync(transition, version);
        await BeginNamesAsync(transition, version);
    }

    /// <summary>The time since the slide now on show was recorded as a step (when the photo is really at rest, for the names in a saved video).</summary>
    private readonly System.Diagnostics.Stopwatch _stepClock = new();

    private async Task ShowCurrentCoreAsync(ISlideTransition transition)
    {
        if (_session is not { } session)
            return;
        if (_recorder.StepCount > 0)
            _recorder.CloseStep(session.LastStay); // the slide before really stayed this long (the beat decided, not the plan)
        PlanCaption(session.Current, transition);
        NameFaceToFace(transition); // before the step is recorded: the video draws the names the move was given
        _recorder.Step(session.Current, transition, session.PhotoTime);
        _stepClock.Restart();
        var version = ++_version;
        var slide = session.Current;
        UpdateCount();
        FinishTransition(); // a step during a fade: the fade ends at once and the next starts from there
        ResetFrames(); // a move stepped past while it was being prepared never ran its end: its white print border must not stay behind the next photo
        var layer = ReferenceEquals(_front, _a) ? _b : _a;
        layer.Version = version;
        ClearLayer(layer);
        Flatten(layer); // whatever a move left on it, the next photo starts flat and centred
        _loading = true;
        try
        {
            if (slide.IsVideo)
                await LoadVideoAsync(layer, slide, version);
            else
                await LoadPhotoAsync(layer, slide, version);
        }
        finally
        {
            if (version == _version)
                _loading = false;
        }
        if (version != _version || _session is null)
            return;
        var outgoing = _front;
        _front = layer;
        if (slide.IsVideo && !session.IsPaused && layer.Error.Text.Length == 0)
            layer.Player.Play();
        var from = _prev;
        _prev = slide;
        _prevIndex = session.Index;
        try
        {
            if (transition is LightTableTransition && outgoing is not null)
            {
                await RunTableAsync(transition, outgoing, layer, version);
                DecodeAhead(session);
                return;
            }
            if (transition is FaceToFaceTransition faces && outgoing is not null)
            {
                await RunFaceToFaceAsync(faces, outgoing, layer, version);
                DecodeAhead(session);
                return;
            }
            if (transition is WashingLineTransition line && outgoing is not null)
            {
                await RunWashingLineAsync(line, outgoing, layer, version);
                DecodeAhead(session);
                return;
            }
            if (transition is PhotoPileTransition pile && outgoing is not null)
            {
                await RunPhotoPileAsync(pile, outgoing, layer, version);
                DecodeAhead(session);
                return;
            }
            if (IsAmbientMove(transition) && transition is not (WashingLineTransition or FaceToFaceTransition or PhotoPileTransition) && outgoing is not null && from is not null && StageFor(transition) is { IsReady: true })
            {
                await RunAmbientAsync(transition, from, outgoing, layer, session, version);
                DecodeAhead(session);
                return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Whatever goes wrong inside a move, the show goes on: the new photo is put on screen as it is.
            App.Trace($"slideshow move {transition.Key} failed: {ex.Message}");
            if (outgoing is not null)
                EmergencyFinish(outgoing, layer);
            DecodeAhead(session);
            return;
        }
        RunTransition(transition, outgoing, layer, () =>
        {
            if (outgoing is not null && !ReferenceEquals(outgoing, _front))
                ClearLayer(outgoing); // stops its video and lets go of its file
        });
        DecodeAhead(session);
    }

    private async Task LoadPhotoAsync(Layer layer, Slide slide, int version)
    {
        try
        {
            var source = await Decoded(slide.Path);
            if (version == _version)
                layer.Image.Source = source; // a decode stepped past must not land on the layer the next one uses
        }
        catch (Exception ex)
        {
            if (version == _version)
                layer.Error.Text = Tr("This photo cannot be shown. {0}", ex.Message);
        }
    }

    private async Task LoadVideoAsync(Layer layer, Slide slide, int version)
    {
        try
        {
            // The file is opened off the UI thread (see ImageLoader on why).
            var file = await Task.Run(async () => await StorageFile.GetFileFromPathAsync(slide.Path));
            if (version != _version)
                return;
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Opened(MediaPlayer sender, object args) => opened.TrySetResult();
            void Failed(MediaPlayer sender, MediaPlayerFailedEventArgs args) => opened.TrySetResult();
            layer.Player.MediaOpened += Opened;
            layer.Player.MediaFailed += Failed;
            try
            {
                layer.Player.Source = MediaSource.CreateFromStorageFile(file);
                layer.Video.Visibility = Visibility.Visible;
                // The fade starts once the first frame can show; a slow file doesn't hold the show for long.
                await Task.WhenAny(opened.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            }
            finally
            {
                layer.Player.MediaOpened -= Opened;
                layer.Player.MediaFailed -= Failed;
            }
        }
        catch (Exception ex)
        {
            if (version == _version)
                ShowVideoFailed(layer, ex.Message);
        }
    }

    private void ShowVideoFailed(Layer layer, string message)
    {
        layer.Error.Text = Tr("This video cannot be played. {0}", message);
        layer.Video.Visibility = Visibility.Collapsed;
        if (ReferenceEquals(layer, _front) || layer.Version == _version)
            _session?.VideoFailed(); // it stays for the time per photo, with the message
    }

    private Task<ImageSource> Decoded(string path)
    {
        if (!_decoded.TryGetValue(path, out var task) || task.IsFaulted)
            _decoded[path] = task = ImageLoader.DecodeAsync(path, _maxSize);
        return task;
    }

    // The next two photos are decoded while this one shows, so each is ready when its time comes; the ones left
    // behind are let go of (only the one before stays, for Back).
    private void DecodeAhead(SlideshowSession session)
    {
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = Math.Max(0, session.Index - 1); i <= Math.Min(session.Slides.Count - 1, session.Index + 2); i++)
        {
            if (!session.Slides[i].IsVideo)
                keep.Add(session.Slides[i].Path);
        }
        foreach (var path in _decoded.Keys.Where(p => !keep.Contains(p)).ToList())
        {
            LetGoLater(_decoded[path]);
            _decoded.Remove(path);
        }
        foreach (var path in keep)
            _ = Decoded(path);
    }

    /// <summary>
    /// Lets go of a slide's picture once no layer shows it. Each is up to 45 MB outside .NET, so a long show that left them to
    /// the garbage collector grew by gigabytes (Lasse 2027-01-02). The wait is longer than any move that may still draw it.
    /// </summary>
    private async void LetGoLater(Task<ImageSource> decoding)
    {
        try
        {
            var picture = await decoding;
            do
                await Task.Delay(TimeSpan.FromSeconds(20));
            while (ReferenceEquals(_a.Image.Source, picture) || ReferenceEquals(_b.Image.Source, picture));
            ImageLoader.Release(picture);
        }
        catch (Exception)
        {
            // It was never decoded: nothing to let go of.
        }
    }

    private void ClearTitleCover()
    {
        var cover = TitleCover.Source;
        TitleCover.Source = null;
        ImageLoader.Release(cover);
    }

    // ---- Transitions ----

    private void RunTransition(ISlideTransition transition, Layer? outgoing, Layer? incoming, Action? done, int samples = 16)
    {
        FinishTransition();
        if (outgoing is not null)
            Canvas.SetZIndex(outgoing.Root, 1);
        if (incoming is not null)
            Canvas.SetZIndex(incoming.Root, 2);
        var frames = SlideTransitions.Sample(transition, samples);
        var last = frames[^1].Frame;
        void Finish()
        {
            _finishTransition = null;
            _transitionEnd.Stop();
            if (outgoing is not null)
                SetFrame(outgoing.Root, last.Outgoing, stop: true);
            if (incoming is not null)
                SetFrame(incoming.Root, last.Incoming, stop: true);
            done?.Invoke();
        }
        if (transition.Duration <= TimeSpan.Zero || frames.Count < 2)
        {
            Finish();
            return;
        }
        try
        {
            var compositor = Microsoft.UI.Xaml.Media.CompositionTarget.GetCompositorForCurrentThread();
            if (outgoing is not null)
                Animate(compositor, outgoing.Root, frames.Select(f => (f.T, f.Frame.Outgoing)).ToList(), transition.Duration);
            if (incoming is not null)
                Animate(compositor, incoming.Root, frames.Select(f => (f.T, f.Frame.Incoming)).ToList(), transition.Duration);
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow transition {transition.Key}: {ex.Message}");
            Finish();
            return;
        }
        _finishTransition = Finish;
        _transitionEnd.Interval = transition.Duration + TimeSpan.FromMilliseconds(50);
        _transitionEnd.Start();
    }

    /// <summary>
    /// Puts a layer back flat, unturned and centred: the moves turn and project the layers (the photo pile with a matrix,
    /// the washing line with a turn), and a layer that kept any of it showed its next photo tilted in a corner.
    /// </summary>
    private void Flatten(Layer layer)
    {
        if (_pileMatrices.Count > 0)
            ResetPileMatrices();
        layer.Root.TransformMatrix = Matrix4x4.Identity;
        layer.Root.Rotation = 0;
        layer.Root.CenterPoint = new Vector3((float)Stage.ActualWidth / 2, (float)Stage.ActualHeight / 2, 0);
    }

    /// <summary>A transition under way ends at once, at its last frame.</summary>
    private void FinishTransition() => _finishTransition?.Invoke();

    // The frames become keyframes with straight lines between them, so the curve is Core's, not the compositor's.
    // Scale and movement are only animated when the transition uses them (the fade doesn't).
    private void Animate(Compositor compositor, UIElement element, IReadOnlyList<(double T, LayerFrame Frame)> frames, TimeSpan duration)
    {
        var linear = compositor.CreateLinearEasingFunction();
        SetFrame(element, frames[0].Frame, stop: true);
        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.Target = "Opacity";
        opacity.Duration = duration;
        foreach (var (t, f) in frames)
            opacity.InsertKeyFrame((float)t, (float)f.Opacity, linear);
        Start(element, opacity);
        if (frames.Any(f => f.Frame.Scale != 1))
        {
            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.Target = "Scale";
            scale.Duration = duration;
            foreach (var (t, f) in frames)
                scale.InsertKeyFrame((float)t, new Vector3((float)f.Scale, (float)f.Scale, 1), linear);
            Start(element, scale);
        }
        if (frames.Any(f => f.Frame.OffsetX != 0 || f.Frame.OffsetY != 0) && element is FrameworkElement fe)
        {
            var move = compositor.CreateVector3KeyFrameAnimation();
            move.Target = "Translation";
            move.Duration = duration;
            foreach (var (t, f) in frames)
                move.InsertKeyFrame((float)t, new Vector3((float)(f.OffsetX * fe.ActualWidth), (float)(f.OffsetY * fe.ActualHeight), 0), linear);
            Start(element, move);
        }
    }

    private void Start(UIElement element, CompositionAnimation animation)
    {
        element.StartAnimation(animation);
        _running.Add((element, animation));
    }

    // Stops the element's animations, so the values set next hold (an animation running would win over them).
    private void SetFrame(UIElement element, LayerFrame frame, bool stop)
    {
        if (stop)
        {
            foreach (var running in _running.Where(r => ReferenceEquals(r.Element, element)).ToList())
            {
                try
                {
                    element.StopAnimation(running.Animation);
                }
                catch (Exception ex)
                {
                    App.Trace($"slideshow stop animation: {ex.Message}");
                }
                _running.Remove(running);
            }
        }
        element.Opacity = frame.Opacity;
        try
        {
            element.Scale = new Vector3((float)frame.Scale, (float)frame.Scale, 1);
            var size = (element as FrameworkElement)?.ActualSize ?? Vector2.Zero;
            element.Translation = new Vector3((float)(frame.OffsetX * size.X), (float)(frame.OffsetY * size.Y), 0);
        }
        catch (Exception ex)
        {
            App.Trace($"slideshow frame: {ex.Message}"); // the opacity is set: a photo that can't be moved still shows
        }
    }

    /// <summary>
    /// A move that failed half-way: everything it drew is taken away and the new photo shows as it rests, so the show can
    /// never stay black or half-drawn.
    /// </summary>
    private void EmergencyFinish(Layer outgoing, Layer incoming)
    {
        _finishTransition = null;
        _transitionEnd.Stop();
        void Guard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                App.Trace($"slideshow emergency {what}: {ex.Message}");
            }
        }
        foreach (var layer in new[] { outgoing, incoming })
        {
            foreach (var running in _running.Where(r => ReferenceEquals(r.Element, layer.Root) || ReferenceEquals(r.Element, layer.Frame)).ToList())
            {
                Guard("stop", () => running.Element.StopAnimation(running.Animation));
                _running.Remove(running);
            }
        }
        Guard("table", () => EndTable(outgoing, incoming));
        Guard("line", () => EndLine(outgoing, incoming));
        Guard("faces", () => EndFaces(outgoing, incoming));
        Guard("pile", () => EndPile(outgoing, incoming));
        Guard("incoming opacity", () => incoming.Root.Opacity = 1);
        Guard("incoming scale", () => incoming.Root.Scale = new Vector3(1, 1, 1));
        Guard("incoming move", () => incoming.Root.Translation = Vector3.Zero);
        Guard("incoming turn", () => incoming.Root.Rotation = 0);
        Guard("outgoing opacity", () => outgoing.Root.Opacity = 0);
        Canvas.SetZIndex(outgoing.Root, 1);
        Canvas.SetZIndex(incoming.Root, 2);
        Guard("outgoing clear", () =>
        {
            if (!ReferenceEquals(outgoing, _front))
                ClearLayer(outgoing);
        });
    }

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var center = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);
        try
        {
            LayerA.CenterPoint = center;
            LayerB.CenterPoint = center;
        }
        catch (UnauthorizedAccessException ex)
        {
            // WinUI refuses a CenterPoint while an element's composition visual is in use (a move running while the size changes).
            App.Trace($"slideshow centre point: {ex.Message}");
        }
        TableBg.Width = e.NewSize.Width;
        TableBg.Height = e.NewSize.Height;
        // Photos are decoded at the screen's size, not the camera's.
        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        _maxSize = (uint)Math.Clamp(Math.Max(e.NewSize.Width, e.NewSize.Height) * scale, 800, 4096);
    }

    // ---- Ending ----

    private void ShowEndCard()
    {
        if (_endCardUp)
            return;
        _endCardUp = true;
        _ticker.Stop();
        ShowBar(false);
        _endScript = RecordedScript(); // before the music is let go: the script holds its songs
        _endMusic = _music; // a show that ran out of photos early lets the song play to the end of its phrase
        _music?.Release(atPhraseEnd: _endMusic?.PlayOnce == true);
        _music = null;
        EndCard.OpacityTransition = _animations ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(300) } : null;
        EndCard.Visibility = Visibility.Visible;
        EndCard.Opacity = 1;
        EndSaveButton.Focus(FocusState.Programmatic);
    }

    private void EndSave_Click(object sender, RoutedEventArgs e)
    {
        var script = _endScript;
        _ending = true;
        _ = CloseAsync();
        if (script is not null)
            SaveVideoRequested?.Invoke(script);
    }

    private void EndAgain_Click(object sender, RoutedEventArgs e)
    {
        _ending = true;
        _ = CloseAsync();
        PlayAgainRequested?.Invoke();
    }

    private void EndClose_Click(object sender, RoutedEventArgs e) => End();

    private async Task CloseAsync()
    {
        var version = ++_version;
        var last = _session?.Current.Path;
        _ticker.Stop();
        ShowBar(false);
        _endMusic?.Release(); // a song still waiting for its phrase end stops now
        _endMusic = null;
        _music?.Release(); // fades out while the picture does
        _music = null;
        var closing = SlideTransitions.Closing(_animations);
        if (_front is { } front && closing.Duration > TimeSpan.Zero)
        {
            front.Player.Pause();
            var faded = new TaskCompletionSource();
            RunTransition(closing, front, null, () => faded.TrySetResult());
            await faded.Task;
            if (version != _version)
                return; // a new show started meanwhile
        }
        StopEverything();
        Visibility = Visibility.Collapsed;
        Ended?.Invoke(last);
    }

    /// <summary>Shows the "why this song" note (null or empty hides it).</summary>
    public void ShowWhy(string? text)
    {
        WhyText.Text = text ?? "";
        WhyPanel.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void StopEverything()
    {
        WhyPanel.Visibility = Visibility.Collapsed;
        ClearNames();
        HideCaption();
        _endCardUp = false;
        _endScript = null;
        EndCard.Visibility = Visibility.Collapsed;
        EndCard.Opacity = 0;
        FinishTransition();
        StopAmbient();
        _titleVersion++;
        _titleLeft = TimeSpan.Zero;
        _departing = false;
        _departure = null;
        HideNowPlaying(fade: false);
        _endMusic?.Release();
        _endMusic = null;
        TitleCardView.Opacity = 0;
        TitleCardView.Visibility = Visibility.Collapsed;
        ClearTitleCover();
        _music?.Release();
        _music = null;
        MuteButton.Visibility = Visibility.Collapsed;
        _ticker.Stop();
        _barHider.Stop();
        ClearLayer(_a);
        ClearLayer(_b);
        LayerA.Opacity = 0;
        LayerB.Opacity = 0;
        _front = null;
        foreach (var decoding in _decoded.Values)
            LetGoLater(decoding);
        _decoded.Clear();
        _session = null;
        _loading = false;
        ControlBar.Opacity = 0;
        ControlBar.IsHitTestVisible = false;
    }

    /// <summary>
    /// Hides the white print borders of both layers and stops what animates them. A move that is stepped past while it prepares
    /// (before it starts) returns without its end; its border, still sized to the old photo, then showed as a white frame around a
    /// portrait photo that came after a landscape one (Lasse 2026-12-15).
    /// </summary>
    private void ResetFrames()
    {
        foreach (var layer in new[] { _a, _b })
        {
            foreach (var running in _running.Where(r => ReferenceEquals(r.Element, layer.Frame)).ToList())
            {
                try
                {
                    running.Element.StopAnimation(running.Animation);
                }
                catch (Exception ex)
                {
                    App.Trace($"slideshow stop frame animation: {ex.Message}");
                }
                _running.Remove(running);
            }
            layer.Frame.Visibility = Visibility.Collapsed;
            layer.Frame.Scale = Vector3.One;
        }
    }

    private static void ClearLayer(Layer layer)
    {
        layer.Player.Pause();
        if (layer.Player.Source is MediaSource source)
        {
            layer.Player.Source = null;
            source.Dispose();
        }
        layer.Video.Visibility = Visibility.Collapsed;
        layer.Image.Source = null;
        layer.Error.Text = "";
    }

    // ---- Controls ----

    private void TogglePause()
    {
        if (_session is not { } session)
            return;
        if (SkipTitle())
            return;
        session.TogglePause();
        _music?.SetPaused(session.IsPaused);
        if (_front is { } front && session.Current.IsVideo && front.Player.Source is not null)
        {
            if (session.IsPaused)
                front.Player.Pause();
            else
                front.Player.Play();
        }
        UpdatePauseButton();
        ShowBar(true);
    }

    private void UpdatePauseButton()
    {
        var paused = _session?.IsPaused ?? false;
        PauseIcon.Glyph = paused ? "" : "";
        AutomationProperties.SetName(PauseButton, paused ? Tr("Play") : Tr("Pause"));
    }

    private void UpdateCount()
    {
        if (_session is { } session)
            CountText.Text = Tr("{0} of {1}", session.Index + 1, session.Slides.Count);
    }

    private void ShowBar(bool show)
    {
        _barHider.Stop();
        ControlBar.Opacity = show ? 1 : 0;
        ControlBar.IsHitTestVisible = show;
        // It stays while paused or under the mouse.
        if (show && _session is { IsPaused: false } && !_pointerOnBar)
            _barHider.Start();
    }

    private Windows.Foundation.Point? _lastPointer;

    private void Root_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        // A pointer that didn't move (Windows sends one when the layout changes) doesn't bring the controls up.
        var at = e.GetCurrentPoint(this).Position;
        if (_lastPointer is { } was && Math.Abs(was.X - at.X) < 2 && Math.Abs(was.Y - at.Y) < 2)
            return;
        _lastPointer = at;
        if (IsPlaying)
            ShowBar(true);
    }

    private void ControlBar_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _pointerOnBar = true;
        _barHider.Stop();
    }

    private void ControlBar_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointerOnBar = false;
        ShowBar(ControlBar.Opacity > 0);
    }

    // The buttons take no focus (IsTabStop off), so Space always pauses rather than pressing the last one clicked.
    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (!SkipTitle())
            Apply(_session?.Back() ?? SlideStep.Stay);
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (!SkipTitle())
            Apply(_session?.Next() ?? SlideStep.Stay);
    }

    private void Pause_Click(object sender, RoutedEventArgs e) => TogglePause();

    private void Close_Click(object sender, RoutedEventArgs e) => End();

    // ---- Title card ----

    private static readonly TimeSpan TitleTime = TimeSpan.FromSeconds(MusicFit.TitleSeconds);
    private TimeSpan _titleLeft;
    private int _titleVersion;

    /// <summary>Shows the opening card over the first photo for a few seconds; the photo's own time starts after it.</summary>
    private async Task ShowTitleAsync(TitleCard card)
    {
        var version = ++_titleVersion;
        TitleText.Text = card.Title;
        TitleDates.Text = card.Dates ?? "";
        TitleDates.Visibility = card.Dates is null ? Visibility.Collapsed : Visibility.Visible;
        TitleSong.Text = card.Song ?? "";
        TitleSongRow.Visibility = card.Song is null ? Visibility.Collapsed : Visibility.Visible;
        ClearTitleCover();
        if (card.CoverPath is { } cover)
        {
            try
            {
                var image = await ImageLoader.DecodeAsync(cover, _maxSize);
                if (version != _titleVersion)
                {
                    ImageLoader.Release(image);
                    return;
                }
                TitleCover.Source = image;
            }
            catch (Exception ex)
            {
                App.Trace($"slideshow title cover: {ex.Message}");
            }
        }
        if (version != _titleVersion || _session is null)
            return;
        TitleCardView.Visibility = Visibility.Visible;
        FitTitle();
        _titleLeft = TitleTime;
        FadeTitle(1);
    }

    /// <summary>Sizes the card's title to a fifth to two fifths of the display's width (longer titles wrap at two fifths).</summary>
    private void FitTitle()
    {
        var display = Stage.ActualWidth > 0 ? Stage.ActualWidth : ActualWidth;
        if (display <= 0)
            return;
        const double baseSize = 56;
        TitleText.FontSize = baseSize;
        TitleText.MaxWidth = double.PositiveInfinity;
        TitleText.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var natural = TitleText.DesiredSize.Width;
        if (natural <= 0)
            return;
        var width = TitleCards.TitleWidth(natural, display);
        // Shorter than a fifth: bigger letters; longer than two fifths: the base size scaled to the display, wrapped.
        TitleText.FontSize = natural <= width ? Math.Clamp(baseSize * width / natural, baseSize, 220)
                                              : Math.Max(baseSize, display / 34);
        TitleText.MaxWidth = display * TitleCards.TitleMaxShare;
    }

    /// <summary>Cuts or fades the card (animations off: just shown or gone, which is a plain change).</summary>
    private void FadeTitle(double to)
    {
        TitleCardView.OpacityTransition = _animations ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(to > 0 ? 600 : 800) } : null;
        TitleCardView.Opacity = to;
    }

    private void HideTitle()
    {
        _titleLeft = TimeSpan.Zero;
        StartDeparture(); // the flight from home, if the show has one, comes after the card
        FadeTitle(0);
        var version = _titleVersion;
        // Collapse once faded, so the card is not laid out behind the photos.
        var delay = _animations ? TimeSpan.FromMilliseconds(850) : TimeSpan.Zero;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = delay == TimeSpan.Zero ? TimeSpan.FromMilliseconds(1) : delay;
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (version == _titleVersion && _titleLeft <= TimeSpan.Zero)
            {
                TitleCardView.Visibility = Visibility.Collapsed;
                ClearTitleCover();
            }
        };
        timer.Start();
    }

    /// <summary>A key or button while the card shows takes the card away instead; true when it did.</summary>
    private bool SkipTitle()
    {
        if (_departing)
        {
            _finishTransition?.Invoke(); // a key during the flight from home ends it on the first photo
            return true;
        }
        if (_titleLeft <= TimeSpan.Zero)
            return false;
        HideTitle();
        return true;
    }

    // ---- Music ----

    private SlideshowMusic? _music, _endMusic;

    private bool _firstSongOnCard;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _nowPlayingHider;

    /// <summary>A song starts: its name shows at the bottom right for a few seconds (the first one is on the title card).</summary>
    private void SongStarted(PhotoGallery.Core.Music.Song song)
    {
        if (_firstSongOnCard)
        {
            _firstSongOnCard = false;
            return;
        }
        if (TitleCards.SongText(song) is not { } text)
            return;
        NowPlayingText.Text = text;
        NowPlaying.Visibility = Visibility.Visible;
        NowPlaying.OpacityTransition = _animations ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(500) } : null;
        NowPlaying.Opacity = 1;
        _nowPlayingHider ??= CreateNowPlayingHider();
        _nowPlayingHider.Stop();
        _nowPlayingHider.Start();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateNowPlayingHider()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(6);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => HideNowPlaying(fade: true);
        return timer;
    }

    private void HideNowPlaying(bool fade)
    {
        _nowPlayingHider?.Stop();
        NowPlaying.OpacityTransition = fade && _animations ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(500) } : null;
        NowPlaying.Opacity = 0;
        if (!fade)
            NowPlaying.Visibility = Visibility.Collapsed;
    }

    private void StartMusic(SlideshowMusic? music, bool firstIsVideo, bool firstSongOnCard)
    {
        _music = music;
        if (music is not null)
            music.StillToShow = () => _session?.SecondsStillToShow ?? 0;
        _firstSongOnCard = firstSongOnCard;
        if (_session is not null)
            _session.Beats = music; // photos change in the song's rhythm when its beats are known
        MuteButton.Visibility = music is null ? Visibility.Collapsed : Visibility.Visible;
        if (music is null)
            return;
        music.MutedChanged += UpdateMuteButton;
        music.SongStarted += SongStarted;
        music.SetDucked(firstIsVideo);
        UpdateMuteButton();
        music.Start();
    }

    private void UpdateMuteButton()
    {
        var muted = _music?.IsMuted ?? false;
        MuteIcon.Glyph = muted ? "\uE74F" : "\uE767";
        AutomationProperties.SetName(MuteButton, muted ? Tr("Play the music") : Tr("Mute the music"));
    }

    private void ToggleMute()
    {
        if (_music is null)
            return;
        _music.ToggleMuted();
        ShowBar(true);
    }

    private void Mute_Click(object sender, RoutedEventArgs e) => ToggleMute();

    // ---- Keys ----

    private static readonly VirtualKey[] Keys =
    [
        VirtualKey.Escape, VirtualKey.Space, VirtualKey.K, VirtualKey.Left, VirtualKey.Right, VirtualKey.PageUp,
        VirtualKey.PageDown, VirtualKey.A, VirtualKey.D, VirtualKey.Up, VirtualKey.Down, VirtualKey.M,
    ];

    private void AddKeyAccelerators()
    {
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        foreach (var key in Keys)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = VirtualKeyModifiers.None };
            accelerator.Invoked += (_, args) =>
            {
                if (Visibility != Visibility.Visible)
                    return;
                args.Handled = true;
                if (_keyHandledByPreview == key)
                    return;
                HandleKey(key);
            };
            KeyboardAccelerators.Add(accelerator);
        }
    }

    private void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e) => PreviewKey(e);

    /// <summary>
    /// A key pressed while the show runs, from the window's PreviewKeyDown (wherever the focus is) or the show's own.
    /// Every key is taken, so the gallery underneath gets none.
    /// </summary>
    public void PreviewKey(KeyRoutedEventArgs e)
    {
        if (e.Handled)
            return;
        _keyHandledByPreview = null;
        if (Visibility != Visibility.Visible)
            return;
        if (_endCardUp && e.Key != VirtualKey.Escape)
            return; // the end card's buttons take Tab, Enter and Space themselves
        e.Handled = true; // the gallery underneath gets no keys while the show runs
        if (Array.IndexOf(Keys, e.Key) < 0)
            return;
        _keyHandledByPreview = e.Key;
        HandleKey(e.Key);
    }

    private void HandleKey(VirtualKey key)
    {
        if (_endCardUp)
        {
            if (key == VirtualKey.Escape)
                End(); // on the end card only Esc has a meaning of its own; the buttons take the rest
            return;
        }
        switch (key)
        {
            case VirtualKey.Escape:
                End();
                break;
            case VirtualKey.M:
                ToggleMute();
                break;
            case VirtualKey.Space or VirtualKey.K:
                TogglePause();
                break;
            case VirtualKey.Right or VirtualKey.PageDown or VirtualKey.D or VirtualKey.Down:
                if (SkipTitle())
                    break;
                Apply(_session?.Next() ?? SlideStep.Stay);
                break;
            case VirtualKey.Left or VirtualKey.PageUp or VirtualKey.A or VirtualKey.Up:
                if (SkipTitle())
                    break;
                Apply(_session?.Back() ?? SlideStep.Stay);
                break;
        }
    }

    private void OnUi(Layer layer, Action action)
    {
        var version = layer.Version;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (layer.Version == version && version == _version && Visibility == Visibility.Visible)
                action();
        });
    }
}
