using Microsoft.UI.Dispatching;
using PhotoGallery.Core.Music;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace PhotoGallery.App;

/// <summary>
/// The music of one slideshow: plays the songs of a <see cref="MusicPlan"/> one after the other (back to the first
/// when the last ends), fading in at the start and out at the end, and quiet while a video plays or the show is
/// paused or muted. Windows' own media player does the sound; nothing here is analysed or sent anywhere.
/// </summary>
public sealed class SlideshowMusic : IDisposable, IBeatClock
{
    /// <summary>While a video plays its own sound, the music keeps this share of its volume.</summary>
    private const double DuckShare = 0.20;
    private const double FadeStep = 0.04; // per 50 ms: about a second from silent to full
    private readonly MediaPlayer _player = new() { AutoPlay = false, IsLoopingEnabled = false };
    private readonly DispatcherQueueTimer _fader;
    private readonly MusicPlan _plan;
    private readonly ISongSource _source;
    private readonly IBeatLookup _beats;
    private readonly double _volume;
    private int _index = -1;
    private double _current;
    private bool _muted, _ducked, _paused, _releasing, _disposed, _animate;

    public SlideshowMusic(MusicPlan plan, ISongSource source, int volumePercent, bool animations, IBeatLookup? beats = null)
    {
        _plan = plan;
        _beats = beats ?? BeatCatalogue.Empty;
        _source = source;
        _volume = Math.Clamp(volumePercent, 0, 100) / 100.0;
        _animate = animations;
        _player.Volume = 0;
        _fader = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _fader.Interval = TimeSpan.FromMilliseconds(50);
        _fader.Tick += (_, _) => Fade();
        var queue = DispatcherQueue.GetForCurrentThread();
        _player.MediaEnded += (_, _) => queue.TryEnqueue(() => { if (!_disposed && !_releasing) PlayNext(); });
        _player.MediaFailed += (_, args) =>
        {
            App.Trace($"slideshow music: {args.ErrorMessage}");
            queue.TryEnqueue(() => { if (!_disposed && !_releasing) PlayNext(); });
        };
    }

    /// <summary>A song starts playing: the first one, and each one that follows when a song ends.</summary>
    public event Action<Song>? SongStarted;

    /// <summary>The song playing now.</summary>
    public Song? Current => _index >= 0 && _index < _plan.Tracks.Count ? _plan.Tracks[_index] : null;

    /// <summary>The songs of the show in playing order with their files, for a video made from the show (songs without a file are left out).</summary>
    public IReadOnlyList<(Song Song, string Path)> Songs()
        => _plan.Tracks.Select(t => (Song: t, Path: _source.PathOf(t))).Where(x => x.Path is not null).Select(x => (x.Song, x.Path!)).ToList();

    /// <summary>The beats of the song playing, when they are known (built-in songs ship with theirs, the user's own are found on this PC).</summary>
    public BeatGrid? Grid
    {
        get
        {
            if (_gridGeneration != Generation) // looked up once per song, not on every tick
            {
                _grid = Current is { } song ? _beats.GridOf(song) : null;
                _gridGeneration = Generation;
            }
            return _grid;
        }
    }

    private BeatGrid? _grid;
    private int _gridGeneration = -1;

    /// <summary>How far the song has played; null before it starts or while it changes.</summary>
    public TimeSpan? Position
    {
        get
        {
            if (_disposed || _releasing || _player.Source is null)
                return null;
            try
            {
                return _player.PlaybackSession.Position;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                return null;
            }
        }
    }

    public int Generation { get; private set; }

    /// <summary>Stops after the last song instead of starting the first again (a show that ends with its music).</summary>
    public bool PlayOnce { get; init; }

    public bool IsMuted => _muted;

    public event Action? MutedChanged;

    public void Start()
    {
        PlayNext();
        _fader.Start();
    }

    public void SetMuted(bool muted)
    {
        _muted = muted;
        MutedChanged?.Invoke();
    }

    public void ToggleMuted() => SetMuted(!_muted);

    /// <summary>Much quieter (a fifth of the volume, not silent) while a video plays its own sound.</summary>
    public void SetDucked(bool ducked) => _ducked = ducked;

    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (_disposed)
            return;
        if (paused)
            _player.Pause();
        else if (_player.Source is not null)
            _player.Play();
    }

    /// <summary>Fades out and disposes itself when quiet.</summary>
    public void Release()
    {
        _releasing = true;
        if (_current <= 0.001 || !_animate)
            Dispose();
    }

    private void PlayNext()
    {
        if (PlayOnce && _index >= 0 && _index + 1 >= _plan.Tracks.Count)
            return;
        for (var tries = 0; tries < _plan.Tracks.Count; tries++)
        {
            _index = (_index + 1) % _plan.Tracks.Count;
            if (_source.PathOf(_plan.Tracks[_index]) is not { } path)
                continue;
            Generation++;
            var old = _player.Source as MediaSource;
            _player.Source = MediaSource.CreateFromUri(new Uri(path));
            old?.Dispose();
            if (!_paused)
                _player.Play();
            SongStarted?.Invoke(_plan.Tracks[_index]);
            return;
        }
    }

    private void Fade()
    {
        if (_disposed)
            return;
        var target = _releasing || _muted || _paused ? 0 : _ducked ? _volume * DuckShare : _volume;
        if (_paused && !_releasing)
            target = _current; // a paused show keeps the volume it had
        if (!_animate)
            _current = target;
        else if (_current < target)
            _current = Math.Min(target, _current + FadeStep);
        else if (_current > target)
            _current = Math.Max(target, _current - FadeStep);
        _player.Volume = _current;
        if (_releasing && _current <= 0.001)
            Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _fader.Stop();
        var source = _player.Source as MediaSource;
        _player.Pause();
        _player.Source = null;
        source?.Dispose();
        _player.Dispose();
    }
}
