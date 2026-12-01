using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Tagging;

/// <summary>
/// Tags the app adds by itself are written as normal tags (e.g. "beach"), so other programs show them
/// like any other tag, plus a hidden list in the app's own XMP field saying which ones came from
/// auto-tagging (see <see cref="ExifTool.AppNamespace"/>). That keeps them apart from the user's own
/// tags, so they can be redone or removed together. Tags from earlier versions are under "ai/" or
/// "Auto/"; they still count as auto tags and become normal tags when a photo is tagged again.
/// </summary>
public static class AutoTags
{
    /// <summary>The tag groups auto tags were in before the hidden list.</summary>
    public static IReadOnlyList<string> Prefixes { get; } = ["ai/", "Auto/"];

    /// <summary>An auto tag from an earlier version, kept in a tag group.</summary>
    public static bool IsAuto(string tag) => Prefixes.Any(p => tag.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether auto-tagging added the tag: it is on the file's hidden list or in an old auto tag group.</summary>
    public static bool IsAuto(string tag, IEnumerable<string> autoTags) =>
        IsAuto(tag) || autoTags.Contains(tag, StringComparer.OrdinalIgnoreCase);

    /// <summary>The tag without an old auto tag group, for showing it.</summary>
    public static string Label(string tag) => IsAuto(tag) ? tag[(tag.IndexOf('/') + 1)..] : tag;

    /// <summary>
    /// The file's tags and hidden list with its earlier auto tags replaced by <paramref name="labels"/>.
    /// A label the user already gave the photo stays their own tag.
    /// </summary>
    public static (IReadOnlyList<string> Tags, IReadOnlyList<string> AutoTags) Replace(
        IEnumerable<string> fileTags, IEnumerable<string> fileAutoTags, IEnumerable<string> labels)
    {
        var earlier = fileAutoTags.ToList();
        var own = TagList.Normalize(fileTags.Where(t => !IsAuto(t, earlier)));
        var auto = TagList.Normalize(labels.Where(l => !own.Contains(l, StringComparer.OrdinalIgnoreCase)));
        return (TagList.Normalize(own.Concat(auto)), auto);
    }

    /// <summary>
    /// The file's tags and hidden list with the auto tags from one list swapped for <paramref name="picked"/>:
    /// earlier auto tags named in <paramref name="list"/> go, all other auto tags stay. Used for tagging with
    /// the settings list, so tags from "Auto-tag with other tags" survive it, and for that command itself, so
    /// running it again with the same words replaces its earlier guesses. A picked label the user already
    /// gave the photo stays their own tag.
    /// </summary>
    public static (IReadOnlyList<string> Tags, IReadOnlyList<string> AutoTags) ReplaceFromList(
        IEnumerable<string> fileTags, IEnumerable<string> fileAutoTags, IEnumerable<string> list, IEnumerable<string> picked)
    {
        var earlier = fileAutoTags.ToList();
        var listed = new HashSet<string>(list.Select(Label), StringComparer.OrdinalIgnoreCase);
        var tags = fileTags.ToList();
        var own = TagList.Normalize(tags.Where(t => !IsAuto(t, earlier)));
        // Old "ai/" style tags always belong to the settings list's tagging, as they did before.
        var keptAuto = tags.Where(t => IsAuto(t, earlier) && !IsAuto(t) && !listed.Contains(t)).ToList();
        var auto = TagList.Normalize(keptAuto.Concat(picked.Where(l => !own.Contains(l, StringComparer.OrdinalIgnoreCase))));
        return (TagList.Normalize(own.Concat(auto)), auto);
    }

    /// <summary>
    /// The file's tags and hidden list without the auto tags named in <paramref name="list"/> (removing one
    /// typed list's guesses); null when the photo has none of them, so it needn't be written. The user's own
    /// tags and other auto tags stay.
    /// </summary>
    public static (IReadOnlyList<string> Tags, IReadOnlyList<string> AutoTags)? RemoveFromList(
        IEnumerable<string> fileTags, IEnumerable<string> fileAutoTags, IEnumerable<string> list)
    {
        var listed = new HashSet<string>(list.Select(Label), StringComparer.OrdinalIgnoreCase);
        var earlier = fileAutoTags.ToList();
        var tags = fileTags.ToList();
        var drop = tags.Where(t => IsAuto(t, earlier) && listed.Contains(Label(t))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (drop.Count == 0)
            return null;
        return (TagList.Normalize(tags.Where(t => !drop.Contains(t))),
                TagList.Normalize(earlier.Where(t => !drop.Contains(t))));
    }

    /// <summary>The one label that fits the photo best, or none when the model rules them all out.</summary>
    public static IReadOnlyList<string> PickBest(IReadOnlyList<string> labels, IReadOnlyList<double> scores) =>
        labels.Select((label, i) => (label, score: scores[i]))
              .Where(x => x.score > 0)
              .OrderByDescending(x => x.score)
              .Take(1)
              .Select(x => x.label)
              .ToList();

    /// <summary>
    /// The labels that reach the threshold, best first, picked from the top of the tag trees down (Lasse,
    /// 2026-12-01). Plain labels count as before: their share of the whole list. A tree like "Animals/…" is
    /// first judged as one: the shares of all its labels added up. Only when that reaches the threshold (it is
    /// an animal photo) are the labels inside compared with each other, again by share, so "Beach", "Sea" and
    /// "Coast" in one tree no longer split the vote and all miss, and a pizza photo isn't given its best
    /// animal. Deeper trees ("Animals/Birds/…") go the same way, and a label that is itself a branch
    /// ("Animals/Birds") is written when its branch passes.
    /// </summary>
    public static IReadOnlyList<string> Pick(IReadOnlyList<string> labels, IReadOnlyList<double> scores, double threshold)
    {
        var items = labels.Select((label, i) => new Scored(label, TagTree.IsPath(label) ? TagTree.Parts(label) : [label], scores[i])).ToList();
        var picked = new List<Scored>();
        PickLevel(items, 0, 1, threshold, picked);
        return picked.OrderByDescending(x => x.Score).Select(x => x.Label).ToList();
    }

    private sealed record Scored(string Label, string[] Parts, double Score);

    private static void PickLevel(List<Scored> items, int depth, double total, double threshold, List<Scored> picked)
    {
        if (total <= 0)
            return;
        foreach (var branch in items.GroupBy(x => x.Parts[depth], StringComparer.OrdinalIgnoreCase))
        {
            var sum = branch.Sum(x => x.Score);
            if (sum / total < threshold)
                continue;
            picked.AddRange(branch.Where(x => x.Parts.Length == depth + 1));
            var below = branch.Where(x => x.Parts.Length > depth + 1).ToList();
            if (below.Count > 0)
                PickLevel(below, depth + 1, below.Sum(x => x.Score), threshold, picked);
        }
    }

    /// <summary>
    /// One label per line; blank lines and repeats are dropped. A label can sit in a tag tree, like
    /// "Animals/Elephant" (also typed "Animals|Elephant"): the photo gets that tree tag, and the model looks
    /// for the last part (see <see cref="Prompt"/>). The old "ai/" and "Auto/" prefixes are dropped.
    /// </summary>
    public static IReadOnlyList<string> ParseList(string text) =>
        TagList.Normalize(text.Split(['\r', '\n']).Select(CleanLabel));

    private static string CleanLabel(string line)
    {
        var label = line.Trim().Replace(",", " ").Replace(";", " ").Replace('|', TagTree.Separator);
        label = string.Join(TagTree.Separator, TagTree.Parts(label));
        return IsAuto(label) ? Label(label) : label;
    }

    /// <summary>
    /// The sentence the model reads for a label. A short sentence works better than the bare word, and
    /// German labels work best in a German sentence (tested with SigLIP 2 on sample photos).
    /// </summary>
    public static string Prompt(string label, string language)
    {
        // "Animals/Elephant": the model looks for an elephant.
        label = TagTree.Leaf(label);
        return language == "de" ? $"ein foto von {label}." : $"this is a photo of {label}.";
    }

    /// <summary>A starter tag list for holiday photos, in German or English.</summary>
    public static IReadOnlyList<string> StarterList(string language) => language == "de" ? German : English;

    private static readonly string[] English =
    [
        "beach", "sea", "lake", "river", "waterfall", "mountains", "forest", "snow", "desert", "landscape",
        "city", "street", "building", "church", "castle", "monument", "museum", "bridge", "market", "hotel",
        "park", "garden", "flowers", "sunset", "night", "sky", "food", "drink", "restaurant", "swimming pool",
        "people", "group photo", "portrait", "selfie", "child", "animal", "wildlife", "dog", "cat", "bird", "horse",
        "car", "boat", "airplane", "train", "bicycle", "sports", "interior", "document", "screenshot",
    ];

    private static readonly string[] German =
    [
        "Strand", "Meer", "See", "Fluss", "Wasserfall", "Berge", "Wald", "Schnee", "Wüste", "Landschaft",
        "Stadt", "Straße", "Gebäude", "Kirche", "Burg", "Denkmal", "Museum", "Brücke", "Markt", "Hotel",
        "Park", "Garten", "Blumen", "Sonnenuntergang", "Nacht", "Himmel", "Essen", "Getränk", "Restaurant", "Schwimmbad",
        "Menschen", "Gruppenfoto", "Porträt", "Selfie", "Kind", "Tier", "Wildtier", "Hund", "Katze", "Vogel", "Pferd",
        "Autos", "Boot", "Flugzeug", "Zug", "Fahrrad", "Sport", "Innenraum", "Dokument", "Bildschirmfoto",
    ];
}
