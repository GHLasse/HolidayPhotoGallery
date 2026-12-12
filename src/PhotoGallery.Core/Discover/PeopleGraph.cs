using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Discover;

/// <summary>One named person in the people graph (DS-3).</summary>
/// <param name="Photos">How many photos and videos they are named in (rejects left out).</param>
public sealed record PersonNode(string Name, int Photos);

/// <summary>
/// A link between two people in the people graph: how often they were in a photo together, how often they were
/// near each other in the same album or trip folder without being in one photo, and how strong that makes the tie.
/// </summary>
/// <param name="Together">Photos with both of them named, a stack of similar shots counted once.</param>
/// <param name="Nearby">Moments (photos close in time in the same album or folder) with both, but no photo of both.</param>
/// <param name="Strength">The weight of the tie: one per photo together (less for big groups), half per moment nearby.</param>
/// <param name="TogetherPhotos">The photos of both of them, best first.</param>
/// <param name="NearbyPhotos">The photos of either of them in the moments they were near each other, in time order.</param>
public sealed record PeopleTie(string A, string B, int Together, int Nearby, double Strength,
                               IReadOnlyList<IndexedPhoto> TogetherPhotos, IReadOnlyList<IndexedPhoto> NearbyPhotos)
{
    /// <summary>Photos together plus moments near each other: what the "at least N shared" filter counts.</summary>
    public int Shared => Together + Nearby;

    /// <summary>All their shared photos in time order, for a slideshow.</summary>
    public IReadOnlyList<IndexedPhoto> PhotosInTimeOrder =>
        TogetherPhotos.Concat(NearbyPhotos)
                      .Distinct(ReferenceEqualityComparer.Instance)
                      .Cast<IndexedPhoto>()
                      .OrderBy(p => p.DateTaken?.Local ?? DateTime.MaxValue)
                      .ThenBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
                      .ToList();

    public bool Joins(string name) =>
        string.Equals(A, name, StringComparison.CurrentCultureIgnoreCase) || string.Equals(B, name, StringComparison.CurrentCultureIgnoreCase);

    public string Other(string name) => string.Equals(A, name, StringComparison.CurrentCultureIgnoreCase) ? B : A;
}

/// <summary>The people graph: everyone named (most photos first) and the ties between them (strongest first).</summary>
public sealed record PeopleGraphData(IReadOnlyList<PersonNode> People, IReadOnlyList<PeopleTie> Ties)
{
    public static readonly PeopleGraphData Empty = new([], []);

    /// <summary>
    /// The part to draw: ties with at least <paramref name="minShared"/> shared photos, between the
    /// <paramref name="maxPeople"/> people on the most photos, at most <paramref name="maxTies"/> of the strongest
    /// ties; people left with no tie are left out (the graph is about who appears together), except up to <paramref name="maxUnlinked"/> people who have no tie at all.
    /// </summary>
    public PeopleGraphData Limit(int maxPeople, int minShared = 1, int maxTies = PeopleGraph.MaxTiesDrawn, int maxUnlinked = 0)
    {
        var withTies = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var tie in Ties)
        {
            if (tie.Shared >= minShared)
            {
                withTies.Add(tie.A);
                withTies.Add(tie.B);
            }
        }
        var people = People.Where(p => withTies.Contains(p.Name)).Take(Math.Max(0, maxPeople)).ToList();
        var shown = new HashSet<string>(people.Select(p => p.Name), StringComparer.CurrentCultureIgnoreCase);
        var ties = Ties.Where(t => t.Shared >= minShared && shown.Contains(t.A) && shown.Contains(t.B)).Take(Math.Max(0, maxTies)).ToList();
        // A person whose only ties were cut by the tie limit would float alone: leave them out too.
        var linked = new HashSet<string>(ties.SelectMany(t => new[] { t.A, t.B }), StringComparer.CurrentCultureIgnoreCase);
        var shownPeople = people.Where(p => linked.Contains(p.Name)).ToList();
        if (maxUnlinked > 0)
        {
            // People named in photos but in none with anyone else: shown too, in a block of their own.
            var tied = new HashSet<string>(Ties.SelectMany(t => new[] { t.A, t.B }), StringComparer.CurrentCultureIgnoreCase);
            shownPeople.AddRange(People.Where(p => !tied.Contains(p.Name)).Take(maxUnlinked));
        }
        return new PeopleGraphData(shownPeople, ties);
    }

    /// <summary>The ties as (person, person, strength) by position in <see cref="People"/>; ties of people not listed are left out.</summary>
    public List<(int A, int B, double Weight)> Links()
    {
        var index = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
        for (var i = 0; i < People.Count; i++)
            index[People[i].Name] = i;
        return Ties.Where(t => index.ContainsKey(t.A) && index.ContainsKey(t.B)).Select(t => (A: index[t.A], B: index[t.B], Weight: t.Strength)).ToList();
    }

    /// <summary>
    /// Only the links worth drawing by default (see <see cref="GraphStructure.Backbone"/>): each person's strongest
    /// few and the very strong ones, with a hub's links (people linked to nearly everyone) left out of the choice; they stay in the list for the count but are not to be drawn.
    /// </summary>
    public PeopleGraphData Strongest()
    {
        var index = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
        for (var i = 0; i < People.Count; i++)
            index[People[i].Name] = i;
        var ties = Ties.Where(t => index.ContainsKey(t.A) && index.ContainsKey(t.B)).ToList();
        var links = ties.Select(t => (A: index[t.A], B: index[t.B], Weight: t.Strength)).ToList();
        var hubs = GraphStructure.Hubs(People.Count, links);
        var keep = GraphStructure.Backbone(People.Count, links, hubs);
        // A hub's own ties stay in the list (the view counts them, but does not draw them).
        return new PeopleGraphData(People, ties.Where((t, k) => keep[k] || hubs[links[k].A] || hubs[links[k].B]).ToList());
    }

    /// <summary>How many people have at least one tie of <paramref name="minShared"/> or more.</summary>
    public int LinkedCount(int minShared = 1) =>
        Ties.Where(t => t.Shared >= minShared).SelectMany(t => new[] { t.A, t.B }).Distinct(StringComparer.CurrentCultureIgnoreCase).Count();
}

/// <summary>
/// Works out who appears together (DS-3, Lasse 2026-12-12), from the people named in the photos only:
/// <list type="bullet">
/// <item>People named in the same photo likely know each other: one point per photo, a stack of similar shots once,
/// and photos of big groups count less so a wedding photo does not tie everyone together.</item>
/// <item>People named in photos taken close in time in the same album (or the same folder, outside albums) likely
/// know each other too: half a point per such moment.</item>
/// <item>Being in the same folder or album alone means nothing, and tags play no part.</item>
/// </list>
/// Rejects never count; private photos only reach here in private mode (the index leaves them out otherwise);
/// people hidden from Discover are left out. Nothing is stored: it is worked out again from the index.
/// </summary>
public static class PeopleGraph
{
    /// <summary>Up to this many people on a photo, every pair gets a full point; more, and each pair gets less.</summary>
    public const int BigGroup = 8;

    /// <summary>Photos this close in time, in the same album or folder, are one moment.</summary>
    public static readonly TimeSpan MomentGap = TimeSpan.FromMinutes(15);

    /// <summary>A moment never runs longer than this, so a long day of photos is not one moment.</summary>
    public static readonly TimeSpan MomentLength = TimeSpan.FromHours(1);

    /// <summary>What a moment near each other is worth, against one photo together.</summary>
    public const double NearbyWeight = 0.5;

    /// <summary>The People page draws this many people at first; "Everyone" adds the rest.</summary>
    public const int DefaultPeopleShown = 150;

    /// <summary>The most ties drawn at once, the strongest first, so the graph stays quick and readable.</summary>
    public const int MaxTiesDrawn = 4000;

    /// <summary>What one photo (or moment) with <paramref name="people"/> people gives each pair in it.</summary>
    public static double GroupWeight(int people) => people <= BigGroup ? 1.0 : (BigGroup - 1.0) / (people - 1);

    /// <param name="photos">The photos shown (the index already leaves private ones out outside private mode).</param>
    /// <param name="stackOf">The stack of similar shots a photo is in (any key), or null; a stack counts once.</param>
    /// <param name="groupOf">The album (or else the folder) a photo is in, for the moments near each other.</param>
    /// <param name="hidden">People hidden from Discover and the graph.</param>
    public static PeopleGraphData Build(IReadOnlyList<IndexedPhoto> photos, Func<IndexedPhoto, string?>? stackOf = null,
                                        Func<IndexedPhoto, string>? groupOf = null, IEnumerable<string>? hidden = null,
                                        CancellationToken cancel = default)
    {
        stackOf ??= _ => null;
        groupOf ??= p => p.Folder;
        var hiddenSet = new HashSet<string>((hidden ?? []).Select(n => n.Trim()), StringComparer.CurrentCultureIgnoreCase);
        // One spelling per person: the first one met.
        var spelling = new Dictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
        var photoCount = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
        var named = new List<(IndexedPhoto Photo, string[] Names)>();
        foreach (var photo in photos)
        {
            if (photo.Rejected || photo.People.Count == 0)
                continue;
            var names = photo.People.Select(p => p.Name.Trim())
                             .Where(n => n.Length > 0 && !hiddenSet.Contains(n))
                             .Select(n => spelling.TryGetValue(n, out var s) ? s : spelling[n] = n)
                             .Distinct(StringComparer.Ordinal)
                             .ToArray();
            if (names.Length == 0)
                continue;
            foreach (var name in names)
                photoCount[name] = photoCount.GetValueOrDefault(name) + 1;
            named.Add((photo, names));
        }

        var pairs = new Dictionary<(string, string), PairWork>();
        static (string, string) Key(string a, string b) => string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);
        PairWork Pair(string a, string b)
        {
            var key = Key(a, b);
            if (!pairs.TryGetValue(key, out var work))
                pairs[key] = work = new PairWork();
            return work;
        }

        // In a photo together.
        foreach (var (photo, names) in named)
        {
            if (names.Length < 2)
                continue;
            cancel.ThrowIfCancellationRequested();
            var weight = GroupWeight(names.Length);
            var stack = stackOf(photo) ?? photo.Path;
            for (var i = 0; i < names.Length; i++)
            {
                for (var j = i + 1; j < names.Length; j++)
                {
                    var work = Pair(names[i], names[j]);
                    work.Stacks[stack] = Math.Max(work.Stacks.GetValueOrDefault(stack), weight);
                    work.Together.Add(photo);
                }
            }
        }

        // Near each other: close in time in the same album or folder, but not in one photo.
        foreach (var moment in Moments(named, groupOf))
        {
            cancel.ThrowIfCancellationRequested();
            var everyone = moment.SelectMany(m => m.Names).Distinct(StringComparer.Ordinal).ToArray();
            if (everyone.Length < 2)
                continue;
            var weight = NearbyWeight * GroupWeight(everyone.Length);
            // The pairs already in one photo of this moment: counted as together, not again as near each other.
            var together = new HashSet<(string, string)>();
            foreach (var (_, names) in moment)
            {
                for (var i = 0; i < names.Length; i++)
                {
                    for (var j = i + 1; j < names.Length; j++)
                        together.Add(Key(names[i], names[j]));
                }
            }
            for (var i = 0; i < everyone.Length; i++)
            {
                for (var j = i + 1; j < everyone.Length; j++)
                {
                    var key = Key(everyone[i], everyone[j]);
                    if (together.Contains(key))
                        continue;
                    var work = Pair(key.Item1, key.Item2);
                    work.Nearby++;
                    work.NearbyStrength += weight;
                    work.Moments.Add(moment); // its photos are picked out only when asked for
                }
            }
        }

        var people = photoCount.OrderByDescending(p => p.Value)
                               .ThenBy(p => p.Key, StringComparer.CurrentCultureIgnoreCase)
                               .Select(p => new PersonNode(p.Key, p.Value))
                               .ToList();
        var ties = pairs.Select(p => new PeopleTie(
                                    p.Key.Item1, p.Key.Item2,
                                    p.Value.Stacks.Count,
                                    p.Value.Nearby,
                                    Math.Round(p.Value.Stacks.Values.Sum() + p.Value.NearbyStrength, 6),
                                    new LazyPhotos(() => Highlights.BestFirst(p.Value.Together)),
                                    new LazyPhotos(() => NearbyPhotosOf(p.Key.Item1, p.Key.Item2, p.Value.Moments))))
                        .OrderByDescending(t => t.Strength)
                        .ThenBy(t => t.A, StringComparer.CurrentCultureIgnoreCase)
                        .ThenBy(t => t.B, StringComparer.CurrentCultureIgnoreCase)
                        .ToList();
        return new PeopleGraphData(people, ties);
    }

    /// <summary>
    /// The moments: photos with people named, per album or folder, in time order, split where the gap reaches
    /// <see cref="MomentGap"/> or the moment would run past <see cref="MomentLength"/>. Only moments of two photos or more.
    /// </summary>
    internal static IEnumerable<List<(IndexedPhoto Photo, string[] Names)>> Moments(
        IEnumerable<(IndexedPhoto Photo, string[] Names)> named, Func<IndexedPhoto, string> groupOf)
    {
        foreach (var group in named.Where(n => n.Photo.DateTaken is not null)
                                   .GroupBy(n => groupOf(n.Photo), StringComparer.OrdinalIgnoreCase))
        {
            var sorted = group.OrderBy(n => n.Photo.DateTaken!.Value.Local).ThenBy(n => n.Photo.Path, StringComparer.OrdinalIgnoreCase).ToList();
            var moment = new List<(IndexedPhoto Photo, string[] Names)>();
            foreach (var item in sorted)
            {
                if (moment.Count > 0)
                {
                    var taken = item.Photo.DateTaken!.Value.Local;
                    if (taken - moment[^1].Photo.DateTaken!.Value.Local >= MomentGap ||
                        taken - moment[0].Photo.DateTaken!.Value.Local > MomentLength)
                    {
                        if (moment.Count > 1)
                            yield return moment;
                        moment = [];
                    }
                }
                moment.Add(item);
            }
            if (moment.Count > 1)
                yield return moment;
        }
    }

    /// <summary>The album folder a photo is in (the deepest one holding it), else the photo's own folder.</summary>
    public static Func<IndexedPhoto, string> AlbumOrFolder(IEnumerable<string> albumFolders)
    {
        var albums = new HashSet<string>(albumFolders.Select(f => f.TrimEnd('\\', '/')).Where(f => f.Length > 0),
                                         StringComparer.OrdinalIgnoreCase);
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return photo =>
        {
            if (known.TryGetValue(photo.Folder, out var found))
                return found;
            var folder = photo.Folder.TrimEnd('\\', '/');
            for (var at = folder; at.Length > 0;)
            {
                if (albums.Contains(at))
                {
                    found = at;
                    break;
                }
                var cut = at.LastIndexOfAny(['\\', '/']);
                if (cut <= 0)
                    break;
                at = at[..cut];
            }
            return known[photo.Folder] = found ?? photo.Folder;
        };
    }

    private static List<IndexedPhoto> NearbyPhotosOf(string a, string b, List<List<(IndexedPhoto Photo, string[] Names)>> moments) =>
        moments.SelectMany(m => m)
               .Where(m => m.Names.Contains(a) || m.Names.Contains(b))
               .Select(m => m.Photo)
               .Distinct(ReferenceEqualityComparer.Instance).Cast<IndexedPhoto>()
               .OrderBy(x => x.DateTaken!.Value.Local)
               .ToList();

    /// <summary>A list worked out the first time it is read: most ties' photos are never looked at.</summary>
    private sealed class LazyPhotos(Func<List<IndexedPhoto>> make) : IReadOnlyList<IndexedPhoto>
    {
        private readonly Lazy<List<IndexedPhoto>> _list = new(make);
        public IndexedPhoto this[int index] => _list.Value[index];
        public int Count => _list.Value.Count;
        public IEnumerator<IndexedPhoto> GetEnumerator() => _list.Value.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class PairWork
    {
        public readonly Dictionary<string, double> Stacks = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<IndexedPhoto> Together = [];
        public int Nearby;
        public double NearbyStrength;
        public readonly List<List<(IndexedPhoto Photo, string[] Names)>> Moments = [];
    }
}
