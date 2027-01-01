namespace PhotoGallery.Core.Slideshow;

/// <summary>
/// The "light table" move between two photos (DS-2, ambient mode): the photo lifts into a white-bordered print tilted
/// on a warm table, the camera glides to the next print, which lifts and settles full screen. 2.0 s: lift 650 ms,
/// glide 600 ms, settle 750 ms. The app draws it in a web page (<c>Assets/ambient/ambient.html</c>); the frames
/// here are the plain version of the same move (the print shrinks, slides out, the next one slides in and grows back),
/// used where the page can't be shown and for a video made from a show later. Both end exactly full screen, at rest.
/// </summary>
public sealed class LightTableTransition : IStretchableMove
{
    public static readonly TimeSpan Time = TimeSpan.FromMilliseconds(2000);

    public const double PrintScale = 0.56;

    public string Key => "light-table";

    public TimeSpan NaturalDuration => Time;

    public double Stretch { get; set; } = 1;

    public (double Min, double Max) StretchRange => (0.8, 1.6);

    public TimeSpan Duration => NaturalDuration * Stretch;

    public TransitionFrame At(double t)
    {
        t = Math.Clamp(t, 0, 1);
        // Phases as fractions of the move: lift 0-.32, glide .32-.62, settle .62-1.
        var lift = Easing.SineInOut(t / 0.32);
        var glide = Easing.SineInOut((t - 0.32) / 0.30);
        var settle = Easing.CubicOut((t - 0.62) / 0.38);
        // The outgoing print shrinks, then slides off to the left, and is gone when the glide ends.
        var outScale = 1 + (PrintScale - 1) * lift;
        var outgoing = new LayerFrame(t < 0.62 ? 1 : 0, outScale, -1.18 * glide);
        // The incoming print waits to the right at print size, slides in, then grows to full screen.
        var inScale = PrintScale + (1 - PrintScale) * settle;
        // Until then it waits unseen at its starting place right of the screen (not hidden at the centre: the GPU animation's
        // straight lines between the sampled frames would then slide it across the screen as it appears).
        var incoming = t < 0.32
            ? new LayerFrame(0, PrintScale, 1.18)
            : new LayerFrame(1, inScale, 1.18 * (1 - glide) * (1 - settle));
        return new TransitionFrame(outgoing, incoming);
    }
}

/// <summary>
/// The bolder story move (DS-2): a camera flight over an open album on the table, 4.8 s. It pulls up and banks, the
/// page turns while the camera hovers, then dives into the print on the new page until that print fills the screen.
/// Drawn by the same web page as the light table; the frames here are a plain dissolve for where it can't be shown.
/// </summary>
public sealed class PageTurnTransition : IStretchableMove
{
    public static readonly TimeSpan Time = TimeSpan.FromMilliseconds(4800);

    private static readonly FadeTransition s_plain = new(TimeSpan.FromMilliseconds(800));

    public string Key => "page-turn";

    public TimeSpan NaturalDuration => Time;

    public double Stretch { get; set; } = 1;

    public (double Min, double Max) StretchRange => (0.75, 1.3);

    public TimeSpan Duration => NaturalDuration * Stretch;

    public TransitionFrame At(double t) => s_plain.At(t);
}

/// <summary>
/// The travel move (DS-2) between two photos taken far apart: the photo shrinks to a pinned photo on a globe and into
/// its pin, a plane flies to the next place, and the next photo grows out of its pin to full screen. 7 to 10 seconds,
/// longer for longer distances. Drawn by <c>Assets/travel/travel.html</c>; the frames here are a plain dissolve.
/// </summary>
public sealed class TravelTransition(SlidePlace from, SlidePlace to) : IStretchableMove
{
    /// <summary>Photos closer than this stay a light table move.</summary>
    public const double MinKm = 500;

    private static readonly FadeTransition s_plain = new(TimeSpan.FromMilliseconds(800));

    public SlidePlace From { get; } = from;

    public SlidePlace To { get; } = to;

    public double Km { get; } = Discover.Highlights.DistanceKm(from.Position, to.Position);

    public string Key => "travel";

    public TimeSpan NaturalDuration => DurationFor(Km);

    public double Stretch { get; set; } = 1;

    public (double Min, double Max) StretchRange => (0.8, 1.35);

    public TimeSpan Duration => NaturalDuration * Stretch;

    /// <summary>7 s for a short hop, 8.5 s across a country or two, 10 s between continents.</summary>
    public static TimeSpan DurationFor(double km) => TimeSpan.FromSeconds(km < 1000 ? 7 : km < 4000 ? 8.5 : 10);

    public TransitionFrame At(double t) => s_plain.At(t);
}

/// <summary>The vehicle of a trip move: a car by default, a boat when most of the way is over water.</summary>
public enum TripVehicle
{
    Car,
    Boat,
}

/// <summary>
/// The trip move (DS-2) between two photos taken a few kilometres to a hundred apart: the photo shrinks to a pinned photo
/// on a flat map and into its pin, a car (or a boat) drives the curved way to the next place, and the next photo grows
/// out of its pin to full screen. 5 to 7 seconds. Drawn by <c>Assets/travel/trip.html</c>; the frames here are a plain
/// dissolve.
/// </summary>
public sealed class TripTransition(SlidePlace from, SlidePlace to, TripVehicle vehicle) : IStretchableMove
{
    /// <summary>Photos closer than this stay a light table move (the same spot, e.g. one sight seen from two corners); the city name must change as well.</summary>
    public const double MinKm = 3;

    /// <summary>Over this share of water along the way, the vehicle is a boat.</summary>
    public const double BoatWaterShare = 0.5;

    private static readonly FadeTransition s_plain = new(TimeSpan.FromMilliseconds(800));

    public SlidePlace From { get; } = from;

    public SlidePlace To { get; } = to;

    public TripVehicle Vehicle { get; } = vehicle;

    public double Km { get; } = Discover.Highlights.DistanceKm(from.Position, to.Position);

    public string Key => Vehicle == TripVehicle.Boat ? "trip-boat" : "trip-car";

    public TimeSpan NaturalDuration => DurationFor(Km);

    public double Stretch { get; set; } = 1;

    public (double Min, double Max) StretchRange => (0.8, 1.4);

    public TimeSpan Duration => NaturalDuration * Stretch;

    /// <summary>5 s for a short hop, 6 s for a day trip, 7 s for the longest ones.</summary>
    public static TimeSpan DurationFor(double km) => TimeSpan.FromSeconds(km < 15 ? 5 : km < 50 ? 6 : 7);

    /// <summary>The boat when more than <see cref="BoatWaterShare"/> of the way is water, else the car (no map: the car).</summary>
    public static TripVehicle VehicleFor(SlidePlace from, SlidePlace to, LandMask? land) =>
        land is not null && land.WaterShare(from.Latitude, from.Longitude, to.Latitude, to.Longitude) > BoatWaterShare ? TripVehicle.Boat : TripVehicle.Car;

    public TransitionFrame At(double t) => s_plain.At(t);
}

/// <summary>The keys of the special moves a show can use, and which the user switched off in Settings.</summary>
public sealed class AmbientOptions(IEnumerable<string>? off = null, int breakEvery = AmbientOptions.Sometimes, bool fadeBetween = false)
{
    public const string LightTable = "light-table", PageTurn = "page-turn", WashingLine = "washing-line", PhotoPile = "photo-pile",
        FaceToFace = "face-to-face", Travel = "travel", Trip = "trip";

    /// <summary>Every move that can be switched off, in the order Settings lists them.</summary>
    public static readonly IReadOnlyList<string> All = [LightTable, WashingLine, PhotoPile, PageTurn, FaceToFace, Travel, Trip];

    /// <summary>How often a special move breaks a run of dissolves on the same day in the same place: rarely 5-8, sometimes 3-5, often 2-3 photos.</summary>
    public const int Rarely = 0, Sometimes = 1, Often = 2;

    public static readonly AmbientOptions Default = new();

    private readonly HashSet<string> _off = new(off ?? [], StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether plain steps between photos fade (800 ms) instead of replacing the photo at once, so a cut can follow the beat (Lasse 2026-12-15).</summary>
    public bool FadeBetween { get; } = fadeBetween;

    /// <summary>The plain step between two photos: an instant replace, or a fade when <see cref="FadeBetween"/>; a cut with animations off too.</summary>
    public ISlideTransition Plain(bool animations) => animations && FadeBetween ? new FadeTransition(SlideTransitions.FadeTime) : SlideTransitions.Cut;

    public int BreakEvery { get; } = Math.Clamp(breakEvery, Rarely, Often);

    public bool IsOn(string key) => !_off.Contains(key);

    /// <summary>The fewest and most photos between two special moves for <see cref="BreakEvery"/> (the most is included).</summary>
    public (int Min, int Max) Gap => BreakEvery switch
    {
        Rarely => (5, 8),
        Often => (2, 3),
        _ => (3, 5),
    };
}

/// <summary>
/// Chooses the move between two slides when a show uses the ambient style (DS-2). Photos of the same day and place just
/// dissolve into each other; a special move breaks that only every 3 to 5 photos (random in that range, set by
/// <see cref="AmbientOptions"/>). A new day (page turn, washing line or photo pile) and a new place (travel, trip) always
/// break it, but never twice in a row.
/// Videos and backward steps dissolve; with Windows' animation effects off every change is a 0.3 s dissolve.
/// </summary>
public sealed class AmbientPlanner(LandMask? land = null, Random? random = null, PersonLinks? links = null, AmbientOptions? options = null)
{
    /// <summary>The dissolve with animations off, and for moves the ambient style doesn't draw.</summary>
    public static readonly TimeSpan PlainFade = TimeSpan.FromMilliseconds(300);

    /// <summary>How long a photo should rest still, at least, after a long move has settled.</summary>
    public static readonly TimeSpan MinRest = TimeSpan.FromMilliseconds(2500);

    private readonly Random _random = random ?? Random.Shared;
    private readonly AmbientOptions _options = options ?? AmbientOptions.Default;
    private int _sinceSpecial;
    private bool _anySpecial;
    private int _target;

    /// <summary>
    /// Whether the show runs in time order (an album or folder). A show that is not (Highlights, favourite people, Discover shelves,
    /// the endless show) has no trigger from a new day, place or scene: a suitable special move comes every few photos.
    /// The endless show plans its own moves (<see cref="Slide.Story"/>).
    /// </summary>
    public bool Chronological { get; set; } = true;

    /// <summary>Who is linked to whom (the people graph), once it has been worked out; without it there is no face to face move.</summary>
    public PersonLinks? Links { get; set; } = links;
    private string? _lastTimeChange;
    private string? _lastBreak;

    /// <summary>The keys of the moves that mean "time has passed", picked from at random for a new day (never the same one twice in a row).</summary>
    public static readonly IReadOnlyList<string> TimeChangePool = ["page-turn", "washing-line", "photo-pile"];

    /// <summary>The moves that can break a run of dissolves on one day in one place (face to face first when it fits).</summary>
    public static readonly IReadOnlyList<string> BreakPool = ["light-table", "washing-line"];

    /// <summary>The photos around the two a move is chosen for: the ones before the first and after the second, the washing line hangs them too, the photo pile lies them in the pile.</summary>
    /// <param name="Show">All the slides of the show: the face to face move takes the people around the two faces from them.</param>
    public sealed record Neighbours(IReadOnlyList<Slide> Before, IReadOnlyList<Slide> After, IReadOnlyList<Slide>? Show = null)
    {
        public static readonly Neighbours None = new([], []);
    }

    /// <summary>
    /// Whether two neighbouring photos are one scene (a loose test, see <see cref="SameScene"/>): then no special move comes between
    /// them. Set by the app once the picture vectors are loaded; until then, and without it, only the time between the shots counts.
    /// </summary>
    public Func<Slide, Slide, bool>? SceneCheck { get; set; }

    private bool IsSameScene(Slide from, Slide to) =>
        SceneCheck is { } check ? check(from, to) : SameScene.Alike(from.Taken is { } a && to.Taken is { } b ? b - a : null, null, null);

    /// <summary>How many scene changes lie between two special moves: a little under the photo gap, as photos of one scene no longer count.</summary>
    private (int Min, int Max) SceneGap
    {
        get
        {
            var (min, max) = _options.Gap;
            var lo = Math.Max(2, min - 1);
            return (lo, Math.Max(lo, max - 1));
        }
    }

    private void Special()
    {
        _sinceSpecial = 0;
        _anySpecial = true;
        _target = 0;
    }

    public ISlideTransition Choose(Slide from, Slide to, bool forward, bool animations, Neighbours? around = null)
    {
        if (!animations)
            return new FadeTransition(PlainFade);
        if (from.IsVideo || to.IsVideo || !forward)
            return _options.Plain(true);
        around ??= Neighbours.None;
        if (to.Story > 0)
            return to.Story == from.Story ? _options.Plain(true) : IntoStory(from, to, around);
        if (!Chronological)
            return ChooseMixed(from, to, around);
        if (_target == 0)
        {
            var (min, max) = SceneGap;
            _target = min + _random.Next(max - min + 1);
        }
        // Only a change of scene counts towards the next special move: photos of one scene follow each other plainly.
        var same = IsSameScene(from, to);
        if (!same)
            _sinceSpecial++;
        // A new place or a new day breaks the run at once, but not straight after another special move.
        if (!same && (!_anySpecial || _sinceSpecial > 1))
        {
            if (IsFar(from, to) && _options.IsOn(AmbientOptions.Travel))
            {
                Special();
                return new TravelTransition(from.Place!, to.Place!);
            }
            if (IsShortTrip(from, to) && _options.IsOn(AmbientOptions.Trip))
            {
                Special();
                return new TripTransition(from.Place!, to.Place!, TripTransition.VehicleFor(from.Place!, to.Place!, land));
            }
            if (IsNewDay(from, to) && TimeChange(from, to, around) is { } time)
            {
                Special();
                return time;
            }
        }
        // The same day in the same place: every few scenes something special, else a plain change. A change to a linked person
        // is the face to face move as soon as the shortest gap has passed.
        if (same)
            return _options.Plain(true);
        if (_sinceSpecial >= SceneGap.Min && _options.IsOn(AmbientOptions.FaceToFace) && FaceToFace(from, to, around) is { } faces)
        {
            _lastBreak = AmbientOptions.FaceToFace;
            Special();
            return faces;
        }
        if (_sinceSpecial >= _target && Break(from, to, around) is { } special)
        {
            Special();
            return special;
        }
        return _options.Plain(true);
    }

    /// <summary>The move the endless show planned into its next story (<see cref="Discover.StoryShow"/>), else the light table. Inside a story photos just follow each other.</summary>
    private ISlideTransition IntoStory(Slide from, Slide to, Neighbours around)
    {
        ISlideTransition? move = !_options.IsOn(to.Opens ?? "") ? null : to.Opens switch
        {
            AmbientOptions.Travel when IsFar(from, to) => new TravelTransition(from.Place!, to.Place!),
            AmbientOptions.Trip when IsShortTrip(from, to) => new TripTransition(from.Place!, to.Place!, TripTransition.VehicleFor(from.Place!, to.Place!, land)),
            AmbientOptions.FaceToFace => FaceToFace(from, to, around),
            AmbientOptions.PhotoPile => PhotoPile(from, to, around),
            _ => null,
        };
        return move ?? (_options.IsOn(AmbientOptions.LightTable) ? new LightTableTransition() : _options.Plain(true));
    }

    /// <summary>
    /// A show that is not in time order: every photo counts, and every few photos the move that fits the pair comes (flight or
    /// trip when far apart, face to face for linked people, else light table). Date, place and scene changes trigger nothing.
    /// </summary>
    private ISlideTransition ChooseMixed(Slide from, Slide to, Neighbours around)
    {
        if (_target == 0)
        {
            var (min, max) = _options.Gap;
            _target = min + _random.Next(max - min + 1);
        }
        _sinceSpecial++;
        if (_sinceSpecial < _target)
            return _options.Plain(true);
        ISlideTransition? special = null;
        if (IsFar(from, to) && _options.IsOn(AmbientOptions.Travel))
            special = new TravelTransition(from.Place!, to.Place!);
        else if (IsShortTrip(from, to) && _options.IsOn(AmbientOptions.Trip))
            special = new TripTransition(from.Place!, to.Place!, TripTransition.VehicleFor(from.Place!, to.Place!, land));
        else if (_options.IsOn(AmbientOptions.FaceToFace) && FaceToFace(from, to, around) is { } faces)
        {
            _lastBreak = AmbientOptions.FaceToFace;
            special = faces;
        }
        else if (_options.IsOn(AmbientOptions.LightTable))
            special = new LightTableTransition();
        if (special is null)
            return _options.Plain(true);
        Special();
        return special;
    }

    /// <summary>A special move for two photos of the same day and place: light table or washing line (never the same twice in a row). The photo pile is only for time changes.</summary>
    private ISlideTransition? Break(Slide from, Slide to, Neighbours around)
    {
        var keys = BreakPool.Where(_options.IsOn).ToList();
        if (keys.Count > 1)
            keys.Remove(_lastBreak ?? "");
        if (keys.Count == 0)
            return null;
        var key = keys[_random.Next(keys.Count)];
        _lastBreak = key;
        return key switch
        {
            "washing-line" => WashingLine(from, to, around),
            _ => new LightTableTransition(),
        };
    }

    /// <summary>People the face to face move shows around the two faces in a show of an album or a trip.</summary>
    public const int FaceToFaceCrowd = 5;

    /// <summary>
    /// The face to face move when the main person changes to someone linked to them in the people graph, else null.
    /// The people around the two faces are others of the show, those linked to the two first; each is linked to the
    /// others they are tied with, and to the first face when they have no tie at all.
    /// </summary>
    private FaceToFaceTransition? FaceToFace(Slide from, Slide to, Neighbours around)
    {
        if (Links is not { } links || SlideFaces.Main(from) is not { } a || SlideFaces.Main(to) is not { } b ||
            string.Equals(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase) || !links.IsLinked(a.Name, b.Name))
            return null;
        var seen = new HashSet<string>([a.Name, b.Name], StringComparer.CurrentCultureIgnoreCase);
        var candidates = new List<FacePerson>();
        foreach (var slide in around.Show ?? [])
        {
            foreach (var face in (slide.Faces ?? []).Where(f => f.Box.Height >= SlideFaces.MinMainHeight).OrderByDescending(f => f.Box.Area))
            {
                if (seen.Add(face.Name))
                    candidates.Add(new FacePerson(face.Name, slide.Path, face.Box));
            }
        }
        var others = candidates
            .OrderByDescending(p => links.Strength(p.Name, a.Name) + links.Strength(p.Name, b.Name))
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(FaceToFaceCrowd)
            .ToList();
        var names = new List<string> { a.Name, b.Name };
        names.AddRange(others.Select(o => o.Name));
        var ties = new List<(int, int)>();
        for (var i = 0; i < names.Count; i++)
        {
            for (var j = i + 1; j < names.Count; j++)
            {
                if (!(i == 0 && j == 1) && links.IsLinked(names[i], names[j]))
                    ties.Add((i, j));
            }
        }
        for (var i = 2; i < names.Count; i++)
        {
            if (!ties.Any(t => t.Item1 == i || t.Item2 == i))
                ties.Add((0, i));
        }
        return new FaceToFaceTransition(from, a, to, b, others, ties);
    }

    /// <summary>One of the time change moves, picked at random, but never the one used last time.</summary>
    private ISlideTransition? TimeChange(Slide from, Slide to, Neighbours around)
    {
        var enabled = TimeChangePool.Where(_options.IsOn).ToList();
        var options = enabled.Where(key => key != _lastTimeChange).ToList();
        if (options.Count == 0)
            options = enabled;
        if (options.Count == 0)
            return null;
        var key = options[_random.Next(options.Count)];
        _lastTimeChange = key;
        return key switch
        {
            "washing-line" => WashingLine(from, to, around),
            "photo-pile" => PhotoPile(from, to, around),
            _ => new PageTurnTransition(),
        };
    }

    /// <summary>A year or more between two photos digs deeper into the pile.</summary>
    public static readonly TimeSpan DeepPileGap = TimeSpan.FromDays(365);

    private static PhotoPileTransition PhotoPile(Slide from, Slide to, Neighbours around)
    {
        // The rest of the pile: the photos skipped between the two first, then the neighbours, nearest first.
        var fillers = (to.Skipped ?? [])
            .Concat(Interleave(around.Before.Reverse().ToList(), around.After))
            .Where(s => !s.IsVideo && s.Path != from.Path && s.Path != to.Path)
            .ToList();
        var deep = from.Taken is { } a && to.Taken is { } b && (b - a).Duration() >= DeepPileGap;
        return new PhotoPileTransition(from, to, fillers, deep ? PhotoPileTransition.DeepDepth : PhotoPileTransition.Depth, Seed(from.Path + "|" + to.Path));
    }

    // The same two photos always give the same pile (string.GetHashCode changes from run to run).
    private static int Seed(string text)
    {
        var hash = 17;
        foreach (var c in text)
            hash = unchecked(hash * 31 + c);
        return hash & 0x7FFFFFFF;
    }

    private static IEnumerable<Slide> Interleave(IReadOnlyList<Slide> a, IReadOnlyList<Slide> b)
    {
        for (var i = 0; i < Math.Max(a.Count, b.Count); i++)
        {
            if (i < a.Count)
                yield return a[i];
            if (i < b.Count)
                yield return b[i];
        }
    }

    private static WashingLineTransition WashingLine(Slide from, Slide to, Neighbours around)
    {
        var prints = new List<Slide>();
        prints.AddRange(around.Before.TakeLast(WashingLineTransition.Beyond));
        var first = prints.Count;
        prints.Add(from);
        prints.AddRange(to.Skipped ?? []);
        var last = prints.Count;
        prints.Add(to);
        prints.AddRange(around.After.Take(WashingLineTransition.Beyond));
        return new WashingLineTransition(prints, first, last) { ShowTimes = !IsNewDay(from, to) };
    }

    /// <summary>Whether both photos have a position and they are at least <see cref="TravelTransition.MinKm"/> apart.</summary>
    public static bool IsFar(Slide from, Slide to) =>
        from.Place is { } a && to.Place is { } b && a.Position.IsValid && b.Position.IsValid &&
        Discover.Highlights.DistanceKm(a.Position, b.Position) >= TravelTransition.MinKm;

    /// <summary>Whether both photos have a position and are between <see cref="TripTransition.MinKm"/> and <see cref="TravelTransition.MinKm"/> apart.</summary>
    public static bool IsShortTrip(Slide from, Slide to)
    {
        if (from.Place is not { } a || to.Place is not { } b || !a.Position.IsValid || !b.Position.IsValid)
            return false;
        var km = Discover.Highlights.DistanceKm(a.Position, b.Position);
        return km >= TripTransition.MinKm && km < TravelTransition.MinKm && CityChanged(a, b);
    }

    /// <summary>Whether the two places have different names (the city, else region or country); an unknown name never counts as a change.</summary>
    public static bool CityChanged(SlidePlace a, SlidePlace b) =>
        !string.IsNullOrWhiteSpace(a.Name) && !string.IsNullOrWhiteSpace(b.Name) &&
        !string.Equals(a.Name.Trim(), b.Name.Trim(), StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Whether the photos were taken on different days (unknown dates never count as a new day).</summary>
    public static bool IsNewDay(Slide from, Slide to) =>
        from.Taken is { } a && to.Taken is { } b && a.Date != b.Date;

    /// <summary>
    /// How much longer a slide should stay so it still rests after the move: a 4.8 s flight would otherwise leave a
    /// 5-second photo almost no time to be looked at.
    /// </summary>
    public static TimeSpan ExtraHold(ISlideTransition transition, TimeSpan photoTime)
    {
        var rest = photoTime - transition.Duration;
        return rest >= MinRest || transition is not (LightTableTransition or PageTurnTransition or WashingLineTransition or FaceToFaceTransition or PhotoPileTransition or TravelTransition or TripTransition) ? TimeSpan.Zero : MinRest - rest;
    }
}
