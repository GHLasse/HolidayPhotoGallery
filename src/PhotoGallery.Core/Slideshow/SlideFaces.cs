using PhotoGallery.Core.Faces;

namespace PhotoGallery.Core.Slideshow;

/// <summary>A named face on a slide's photo: the name and the face's box on the upright photo (fractions of its width and height).</summary>
public sealed record SlideFace(string Name, FaceBox Box);

/// <summary>Which faces of a photo the face to face move may use, and which one is the photo's main person.</summary>
public static class SlideFaces
{
    /// <summary>A face must be at least this high (share of the photo's height) to be the main one: tiny faces in a crowd are no one's story.</summary>
    public const double MinMainHeight = 0.06;

    /// <summary>
    /// The named faces on the upright photo, without the hidden people. <paramref name="people"/> are the faces as stored
    /// (boxes on the stored pixels), <paramref name="orientation"/> the photo's EXIF orientation.
    /// </summary>
    public static IReadOnlyList<SlideFace> Of(IEnumerable<PersonTag> people, int orientation, IEnumerable<string>? hidden = null)
    {
        var skip = new HashSet<string>(hidden ?? [], StringComparer.CurrentCultureIgnoreCase);
        var faces = new List<SlideFace>();
        foreach (var person in people)
        {
            if (string.IsNullOrWhiteSpace(person.Name) || skip.Contains(person.Name))
                continue;
            var box = person.Box.ToUpright(orientation);
            if (IsUsableBox(box))
                faces.Add(new SlideFace(person.Name, box));
        }
        return faces;
    }

    /// <summary>The largest share of the photo a face box may cover: a box round the whole photo is a tag without a drawn face.</summary>
    public const double MaxFaceArea = 0.8;

    /// <summary>
    /// Whether a box really marks a face: it has a size, lies on the photo and doesn't cover (nearly) all of it. A person
    /// tagged without a face box (e.g. named in a program that doesn't draw the face) comes with an empty or whole-photo
    /// box, and the move must not circle the whole photo for them.
    /// </summary>
    public static bool IsUsableBox(FaceBox box) =>
        double.IsFinite(box.X) && double.IsFinite(box.Y) && double.IsFinite(box.Width) && double.IsFinite(box.Height) &&
        box.Width >= 0.01 && box.Height >= 0.01 && box.X >= -0.01 && box.Y >= -0.01 && box.Right <= 1.01 && box.Bottom <= 1.01 &&
        box.Area <= MaxFaceArea;

    /// <summary>The largest named face, if it is at least <see cref="MinMainHeight"/> of the photo's height.</summary>
    public static SlideFace? Main(Slide slide) =>
        slide.Faces is { Count: > 0 } faces && faces.Where(f => IsUsableBox(f.Box)).MaxBy(f => f.Box.Area) is { } best && best.Box.Height >= MinMainHeight ? best : null;
}

/// <summary>
/// Who is linked to whom for the face to face move: two people are linked when the people graph has a tie between them
/// (they were photographed together or near each other). Built once per show from <see cref="Discover.PeopleGraphData"/>.
/// </summary>
public sealed class PersonLinks
{
    public static readonly PersonLinks None = new(Discover.PeopleGraphData.Empty);

    private readonly Dictionary<string, Dictionary<string, double>> _ties = new(StringComparer.CurrentCultureIgnoreCase);

    public PersonLinks(Discover.PeopleGraphData graph)
    {
        foreach (var tie in graph.Ties.Where(t => t.Shared > 0 && !string.Equals(t.A, t.B, StringComparison.CurrentCultureIgnoreCase)))
        {
            Add(tie.A, tie.B, tie.Strength);
            Add(tie.B, tie.A, tie.Strength);
        }
    }

    private PersonLinks()
    {
    }

    /// <summary>The links that can be told from the slides alone (people on one photo), for when the people graph takes too long.</summary>
    public static PersonLinks Of(IEnumerable<Slide> slides)
    {
        var links = new PersonLinks();
        foreach (var names in slides.Select(s => (s.Faces ?? []).Select(f => f.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList()))
        {
            for (var i = 0; i < names.Count; i++)
            {
                for (var j = i + 1; j < names.Count; j++)
                {
                    links.Add(names[i], names[j], 1);
                    links.Add(names[j], names[i], 1);
                }
            }
        }
        return links;
    }

    private void Add(string a, string b, double strength)
    {
        if (!_ties.TryGetValue(a, out var row))
            _ties[a] = row = new Dictionary<string, double>(StringComparer.CurrentCultureIgnoreCase);
        row[b] = row.TryGetValue(b, out var old) ? Math.Max(old, strength) : strength;
    }

    public bool IsLinked(string a, string b) => _ties.TryGetValue(a, out var row) && row.ContainsKey(b);

    /// <summary>How strong the tie is (0 for none).</summary>
    public double Strength(string a, string b) => _ties.TryGetValue(a, out var row) && row.TryGetValue(b, out var s) ? s : 0;
}
