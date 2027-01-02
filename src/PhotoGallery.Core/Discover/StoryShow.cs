using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Discover;

/// <summary>
/// The endless show as a chain of small stories: a few photos that belong together (a person through the years, a stretch of a
/// trip, a place, a moment), then one special move that leads into the next story. The next story and the last photo of the
/// current one are picked together, so the move has a reason: face to face leads to photos of that person, a flight or drive
/// to photos of the new place, the photo pile to the same person, place or time of year at least a year apart.
/// <para>
/// The show runs in rounds: every photo comes up before a round ends. A photo may come again early (but not soon) when a
/// story would otherwise be too short, so the last photos of a round are not thrown together at random.
/// </para>
/// </summary>
public sealed class StoryShow
{
    /// <summary>With fewer photos than this there is nothing to group: the plain shuffled order is used.</summary>
    public const int MinPhotos = 12;

    /// <summary>At most this many slides are shown before a photo may come again to complete a story.</summary>
    public const int MaxRest = 60;

    /// <summary>A jump of this long between two stories that share something is a photo pile.</summary>
    public static readonly TimeSpan TimeJump = TimeSpan.FromDays(365);

    /// <summary>A moment (the story of photos with nothing else in common) reaches this far.</summary>
    public static readonly TimeSpan MomentSpan = TimeSpan.FromDays(30);

    private const int Seeds = 20, EndChoices = 12, RecentStories = 8, MaxScan = 400;

    private enum Kind { Person, Trip, Place, Moment }

    /// <summary>What a story can be about, with its photos in time order.</summary>
    private sealed class Subject(Kind kind, string name)
    {
        public readonly Kind Kind = kind;
        public readonly string Name = name;
        public readonly List<int> Photos = [];
        public int LastStory = int.MinValue / 2;
    }

    /// <param name="Body">All photos but the last, in time order.</param>
    /// <param name="Ends">The photos that could be the last, nearest first; empty when the body is all there is.</param>
    private sealed record Story(Subject Subject, List<int> Body, List<int> Ends);

    private readonly IReadOnlyList<Slide> _slides;
    private readonly PersonLinks _links;
    private readonly AmbientOptions _options;
    private readonly Random _random;
    private readonly List<Subject>[] _subjectsOf;
    private readonly string?[] _main;
    private readonly Dictionary<string, Subject> _people = new(StringComparer.CurrentCultureIgnoreCase);
    private readonly Dictionary<string, List<int>> _portraits = new(StringComparer.CurrentCultureIgnoreCase);
    private readonly Dictionary<string, List<string>> _linked = new(StringComparer.CurrentCultureIgnoreCase);
    private readonly string? _homeCountry;
    private readonly List<string?> _tripNames = [];
    private readonly Subject _moments = new(Kind.Moment, "");

    private readonly bool[] _shown;       // in this round
    private readonly int[] _lastAt;       // the slide number it was last shown at
    private readonly List<int> _unshown;  // may still hold photos shown since; cleaned while picking
    private readonly int _rest;
    private readonly List<Slide> _result = [];

    /// <summary>
    /// The slides of the endless show, at least <paramref name="minSlides"/>. Each carries its story's number
    /// (<see cref="Slide.Story"/>); the first of a story also the move that leads into it (<see cref="Slide.Opens"/>).
    /// </summary>
    /// <param name="slides">The highlights, each once.</param>
    /// <param name="trips">Each trip's name and the paths of its photos.</param>
    public static IReadOnlyList<Slide> Order(IReadOnlyList<Slide> slides, IEnumerable<(string? Name, IReadOnlyList<string> Paths)> trips, PersonLinks links,
                                             AmbientOptions options, Random random, int minSlides = EndlessShow.MinSlides) =>
        slides.Count < MinPhotos
            ? EndlessShow.Order(slides, random, minSlides)
            : new StoryShow(slides, trips, links, options, random).Run(minSlides);

    /// <summary>How many photos a story has: within what Settings says for the photos between two special moves, but at least three.</summary>
    public static (int Min, int Max) StoryLength(AmbientOptions options) => options.BreakEvery switch
    {
        AmbientOptions.Rarely => (6, 8),
        AmbientOptions.Often => (3, 3),
        _ => (4, 5),
    };

    private StoryShow(IReadOnlyList<Slide> slides, IEnumerable<(string? Name, IReadOnlyList<string> Paths)> trips, PersonLinks links, AmbientOptions options, Random random)
    {
        _slides = slides = slides.OrderBy(s => s.Taken ?? DateTime.MinValue).ThenBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToList();
        _links = links;
        _options = options;
        _random = random;
        _shown = new bool[slides.Count];
        _lastAt = new int[slides.Count];
        Array.Fill(_lastAt, int.MinValue / 2);
        _unshown = Enumerable.Range(0, slides.Count).ToList();
        _rest = Math.Min(MaxRest, slides.Count / 3);
        _subjectsOf = new List<Subject>[slides.Count];
        _main = new string?[slides.Count];

        // Photos of the country most were taken in have little in common; there only the city makes a story.
        var located = slides.Where(s => !string.IsNullOrEmpty(s.Country)).ToList();
        var top = located.GroupBy(s => s.Country, StringComparer.OrdinalIgnoreCase).MaxBy(g => g.Count());
        _homeCountry = top is not null && top.Count() * 2 > located.Count ? top.Key : null;

        var tripOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var number = 0;
        foreach (var trip in trips)
        {
            foreach (var path in trip.Paths)
                tripOf.TryAdd(path, number);
            _tripNames.Add(trip.Name);
            number++;
        }

        var subjects = new Dictionary<(Kind, string), Subject>();
        for (var i = 0; i < slides.Count; i++)
        {
            var slide = slides[i];
            _subjectsOf[i] = [];
            _main[i] = slide.IsVideo ? null : SlideFaces.Main(slide)?.Name;
            foreach (var face in (slide.Faces ?? []).Where(f => f.Box.Height >= SlideFaces.MinMainHeight && SlideFaces.IsUsableBox(f.Box)))
                Add(i, Kind.Person, face.Name);
            if (tripOf.TryGetValue(slide.Path, out var t))
                Add(i, Kind.Trip, t.ToString());
            if (!string.IsNullOrEmpty(slide.Country) && !IsHome(slide))
                Add(i, Kind.Place, "country:" + slide.Country);
            if (slide.Place?.Name is { } name && !string.IsNullOrWhiteSpace(name))
                Add(i, Kind.Place, name.Trim());
            _moments.Photos.Add(i);
            if (_main[i] is { } main)
            {
                if (!_portraits.TryGetValue(main, out var list))
                    _portraits[main] = list = [];
                list.Add(i);
            }
        }
        var least = StoryLength(options).Min;
        for (var i = 0; i < slides.Count; i++)
        {
            _subjectsOf[i].RemoveAll(s => s.Photos.Count < least);
            _subjectsOf[i].Add(_moments);
        }
        foreach (var subject in subjects.Values.Where(s => s.Kind == Kind.Person && s.Photos.Count >= least))
            _people[subject.Name] = subject;
        foreach (var a in _portraits.Keys)
            _linked[a] = _people.Keys.Where(b => _portraits.ContainsKey(b) && !SameName(a, b) && links.IsLinked(a, b)).ToList();

        void Add(int photo, Kind kind, string name)
        {
            var key = (kind, name.ToUpperInvariant());
            if (!subjects.TryGetValue(key, out var subject))
                subjects[key] = subject = new Subject(kind, name);
            if (subject.Photos.Count > 0 && subject.Photos[^1] == photo)
                return; // the same person twice on one photo
            subject.Photos.Add(photo);
            _subjectsOf[photo].Add(subject);
        }
    }

    private bool IsHome(Slide slide) => string.Equals(slide.Country, _homeCountry, StringComparison.OrdinalIgnoreCase);

    private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);

    private IReadOnlyList<Slide> Run(int minSlides)
    {
        var number = 1;
        string? opens = null, before = null;
        var current = First();
        while (true)
        {
            current.Subject.LastStory = current.Subject.Kind == Kind.Moment ? current.Subject.LastStory : number;
            var start = _result.Count;
            foreach (var photo in current.Body)
            {
                Show(photo, number, opens);
                opens = null;
            }
            var (next, end, move) = Next(current, number, _lastMove, before);
            if (end >= 0)
                Show(end, number, null);
            _result[start] = _result[start] with { About = About(current.Subject, _result.Skip(start).ToList()) };
            if (_result.Count >= minSlides)
                return _result;
            before = _lastMove;
            _lastMove = opens = move;
            current = next;
            number++;
        }
    }

    private string? _lastMove;

    /// <summary>What a story is about, in words: the person, the trip's name, the place (when all photos are from it), and its first and last day.</summary>
    private StoryAbout About(Subject subject, IReadOnlyList<Slide> story)
    {
        var places = story.Select(s => s.Place).ToList();
        var city = places.All(p => p?.Name is not null && !AmbientPlanner.CityChanged(places[0]!, p)) ? CaptionPlanner.PlaceText(places[0]) : null;
        var title = subject.Kind switch
        {
            Kind.Person => subject.Name,
            Kind.Trip => _tripNames[int.Parse(subject.Name)] is { } name && !string.IsNullOrWhiteSpace(name) ? name : city,
            _ => city ?? (subject.Kind == Kind.Place ? places.Select(p => p?.CountryName).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)) : null),
        };
        return new StoryAbout(title, story[0].Taken, story[^1].Taken, Person: subject.Kind == Kind.Person);
    }

    private void Show(int photo, int story, string? opens)
    {
        _lastAt[photo] = _result.Count;
        _shown[photo] = true;
        _result.Add(_slides[photo] with { Story = story, Opens = opens });
    }

    private Story First()
    {
        for (var tries = 0; tries < 50; tries++)
        {
            var seed = _random.Next(_slides.Count);
            var subject = _subjectsOf[seed][0];
            if (!_slides[seed].IsVideo && subject.Kind != Kind.Moment)
                return Build(subject, seed);
        }
        return Build(_moments, _random.Next(_slides.Count));
    }

    /// <summary>The next story with the current one's last photo (-1 for none left) and the move between them: the best of a handful of random candidates.</summary>
    private (Story Next, int End, string Move) Next(Story current, int number, string? lastMove, string? moveBefore)
    {
        var ends = current.Ends.Where(Rested).ToList();
        var last = current.Body[^1];
        Story? best = null;
        var (bestEnd, bestMove, bestScore) = (-1, AmbientOptions.LightTable, double.NegativeInfinity);
        foreach (var (seed, only) in Candidates(ends.Count > 0 ? ends : [last]))
        {
            foreach (var subject in only is null ? _subjectsOf[seed] : [only])
            {
                // A video can't take part in a special move, so a story only starts with one when it has no other way in.
                var story = Build(subject, seed);
                var head = story.Body[0];
                if (head == last)
                    continue;
                var all = story.Body.Count + Math.Min(1, story.Ends.Count);
                var score = _random.NextDouble() + story.Body.Count(p => !_shown[p]) * 0.3
                            - Math.Max(0, StoryLength(_options).Min - all) * 2
                            - (subject.Kind == Kind.Moment ? 1 : 0)
                            - (subject.Kind != Kind.Moment && number - subject.LastStory < RecentStories ? 3 : 0);
                var choices = ends.Where(e => !story.Body.Contains(e)).ToList();
                if (choices.Count == 0)
                    Try(last, -1, 0);
                for (var i = 0; i < choices.Count; i++)
                    Try(choices[i], choices[i], i * 0.03);

                void Try(int from, int end, double skip)
                {
                    var (move, worth) = Bridge(from, head, subject);
                    var total = score + worth - skip - (move == lastMove ? 1.5 : 0) - (move == moveBefore ? 0.6 : 0);
                    if (total > bestScore)
                        (best, bestEnd, bestMove, bestScore) = (story, end, move, total);
                }
            }
        }
        if (best is null) // can't happen with MinPhotos photos, but an endless show must never stop
            return (Build(_moments, Enumerable.Range(0, _slides.Count).First(p => p != last && !ends.Take(1).Contains(p))), ends.Count > 0 ? ends[0] : -1, AmbientOptions.LightTable);
        return (best, bestEnd, bestMove);
    }

    /// <summary>
    /// Photos the next story could start with: random ones not shown yet, portraits of people linked to someone at the end of
    /// this story (then the story must be about them), and photos that share a person with it.
    /// </summary>
    private List<(int Seed, Subject? Only)> Candidates(IReadOnlyList<int> ends)
    {
        if (_unshown.RemoveAll(p => _shown[p]) > 0 && _unshown.Count == 0)
        {
            Array.Clear(_shown);
            _unshown.AddRange(Enumerable.Range(0, _slides.Count));
        }
        var result = new List<(int, Subject?)>();
        for (var i = 0; i < Seeds; i++)
        {
            var seed = _unshown[_random.Next(_unshown.Count)];
            if (!Rested(seed))
                seed = _random.Next(_slides.Count);
            if (Rested(seed))
                result.Add((seed, null));
        }
        foreach (var person in ends.Select(e => _main[e]).OfType<string>().Distinct(StringComparer.CurrentCultureIgnoreCase).Take(3))
        {
            if (_linked[person] is { Count: > 0 } linked && _options.IsOn(AmbientOptions.FaceToFace))
            {
                for (var i = 0; i < 4; i++)
                {
                    var other = linked[_random.Next(linked.Count)];
                    if (Pick(_portraits[other]) is { } portrait)
                        result.Add((portrait, _people[other]));
                }
            }
            if (_options.IsOn(AmbientOptions.PhotoPile) && Pick(_portraits[person]) is { } again)
                result.Add((again, null));
        }
        if (result.Count == 0)
            result.AddRange(Enumerable.Range(0, _slides.Count).Where(Rested).Take(Seeds).Select(p => (p, (Subject?)null)));
        return result;
    }

    /// <summary>A random one of these not shown in this round yet, or null when a few tries find none.</summary>
    private int? Pick(List<int> photos)
    {
        for (var i = 0; i < 4; i++)
        {
            var photo = photos[_random.Next(photos.Count)];
            if (!_shown[photo] && Rested(photo))
                return photo;
        }
        return null;
    }

    /// <summary>Whether enough slides came since this photo was last shown.</summary>
    private bool Rested(int photo) => _result.Count - _lastAt[photo] > _rest;

    /// <summary>
    /// A story about <paramref name="subject"/> that starts with <paramref name="seed"/>, or a little before it when too little
    /// comes after. A trip or moment goes on photo by photo, a person or place skips ahead through the years.
    /// </summary>
    private Story Build(Subject subject, int seed)
    {
        var (min, max) = StoryLength(_options);
        var length = min + _random.Next(max - min + 1);
        var photos = subject.Photos;
        var start = photos.BinarySearch(seed);
        var body = new List<int> { seed };
        var at = start;
        if (subject.Kind is Kind.Person or Kind.Place)
        {
            var stride = (int)((photos.Count - start) / (double)length * _random.NextDouble());
            while (body.Count < length - 1 && Forward(Math.Min(at + 1 + stride, photos.Count), true) is var (photo, index) && index >= 0)
            {
                body.Add(photo);
                at = index;
            }
        }
        // Next ones not shown yet, then (when those run out) ones shown long ago.
        foreach (var fresh in new[] { true, false })
        {
            while (body.Count < length - 1 && Forward(at + 1, fresh) is var (photo, index) && index >= 0)
            {
                body.Add(photo);
                at = index;
            }
        }
        var ends = new List<int>();
        foreach (var fresh in new[] { true, false })
        {
            for (var from = at + 1; ends.Count < EndChoices && Forward(from, fresh) is var (photo, index) && index >= 0; from = index + 1)
            {
                if (!_slides[photo].IsVideo)
                    ends.Add(photo);
            }
            if (ends.Count > 0)
                break;
        }
        // Too little after the seed: what came before it.
        for (var i = start - 1; i >= 0 && start - i < MaxScan && body.Count + Math.Min(1, ends.Count) < length && InReach(photos[i]); i--)
        {
            if (Rested(photos[i]))
                body.Insert(0, photos[i]);
        }
        return new Story(subject, body, ends);

        (int Photo, int Index) Forward(int from, bool fresh)
        {
            for (var i = from; i < photos.Count && i - from < MaxScan && InReach(photos[i]); i++)
            {
                if (Rested(photos[i]) && !(fresh && _shown[photos[i]]))
                    return (photos[i], i);
            }
            return (-1, -1);
        }

        bool InReach(int photo) => subject.Kind != Kind.Moment ||
            ((_slides[photo].Taken ?? DateTime.MinValue) - (_slides[seed].Taken ?? DateTime.MinValue)).Duration() <= MomentSpan;
    }

    /// <summary>The special move that fits between two stories and how good it is there.</summary>
    private (string Move, double Worth) Bridge(int from, int to, Subject next)
    {
        var (a, b) = (_slides[from], _slides[to]);
        if (a.IsVideo || b.IsVideo)
            return (AmbientOptions.LightTable, -1);
        if (next.Kind == Kind.Person && _options.IsOn(AmbientOptions.FaceToFace) && _main[from] is { } x && _main[to] is { } y &&
            SameName(y, next.Name) && !SameName(x, y) && _links.IsLinked(x, y))
            return (AmbientOptions.FaceToFace, 3);
        if (next.Kind != Kind.Person && _options.IsOn(AmbientOptions.Travel) && AmbientPlanner.IsFar(a, b))
            return (AmbientOptions.Travel, 3);
        if (next.Kind != Kind.Person && _options.IsOn(AmbientOptions.Trip) && AmbientPlanner.IsShortTrip(a, b))
            return (AmbientOptions.Trip, 2.7);
        if (_options.IsOn(AmbientOptions.PhotoPile) && a.Taken is { } s && b.Taken is { } t && (t - s).Duration() >= TimeJump && ShareSomething(a, b))
            return (AmbientOptions.PhotoPile, 2.4);
        return (AmbientOptions.LightTable, 0);
    }

    /// <summary>Whether two photos show the same person, the same place (not just the home country) or the same time of year (a week either way).</summary>
    private bool ShareSomething(Slide a, Slide b)
    {
        if ((a.Faces ?? []).Any(f => (b.Faces ?? []).Any(g => SameName(f.Name, g.Name))))
            return true;
        if (!string.IsNullOrEmpty(a.Country) && !IsHome(a) && string.Equals(a.Country, b.Country, StringComparison.OrdinalIgnoreCase))
            return true;
        if (a.Place?.Name is { Length: > 0 } place && string.Equals(place, b.Place?.Name, StringComparison.CurrentCultureIgnoreCase))
            return true;
        var days = Math.Abs(a.Taken!.Value.DayOfYear - b.Taken!.Value.DayOfYear);
        return Math.Min(days, 365 - days) <= 7;
    }
}
