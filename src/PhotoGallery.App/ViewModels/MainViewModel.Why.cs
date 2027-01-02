using PhotoGallery.Core.Geocoding;
using PhotoGallery.Core.Localization;
using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>The "why this song" note of a slideshow (Settings › Slideshow, off by default).</summary>
public sealed partial class MainViewModel
{
    /// <summary>The songs the last <see cref="MusicFor"/> ranked by mood, best first; empty when it did not.</summary>
    private List<WhyEntry> _why = [];

    private MoodProfile? _whyPhotos;

    /// <summary>Why the last <see cref="MusicFor"/> shuffled own songs instead of choosing by mood.</summary>
    private string? _whyShuffle;

    /// <summary>
    /// The note for the show that plays this plan; null when the setting is off or no music plays.
    /// <paramref name="suggested"/> is the song chosen before the show's length was fitted.
    /// </summary>
    public string? WhySongText(MusicPlan plan, IReadOnlyList<Slide> slides, Song? suggested, double? showSeconds)
    {
        if (!SlideshowWhySong || plan.First is not { } first)
            return null;
        var facts = MusicChooser.Facts(slides, first, HomeCountry());
        var lines = new List<string>
        {
            Tr("Song: {0} ({1})", SongName(first.Title), first.IsBuiltIn ? Tr("built-in") : Tr("your music")),
            SongDetails(first),
        };
        var ranked = _why.FindIndex(e => e.Id == first.Id);
        var changed = suggested is not null && suggested.Id != first.Id;
        if (changed)
            lines.Add(Tr("Chosen first was {0}; this one plays because its length suits the show better", SongName(suggested!.Title)));
        if (ranked >= 0 && _whyPhotos is { } photos)
        {
            var ordered = _why.Where((_, i) => i != ranked).Prepend(_why[ranked]).ToList();
            var moodIds = s_moods.Value.Moods.Select(m => m.Id).ToList();
            if (WhyReport.Build(photos, moodIds, ordered) is { } report)
                lines.AddRange(MoodLines(report));
        }
        else if (!changed && !plan.OpensByName)
        {
            lines.Add(HowChosen(plan.Reason, facts));
        }
        if (_nameMatches.TryGetValue(first.Id, out var match))
            lines.Add(NameLine(match));
        lines.Add(PhotoFacts(facts));
        if (showSeconds is { } seconds)
            lines.Add(Tr("Show length: about {0}", Clock(seconds)));
        var text = string.Join("\n", lines.Where(l => l.Length > 0));
        App.Trace("why this song: " + text.Replace("\n", " | "));
        return text;
    }

    private string HowChosen(MusicReason reason, ChoiceFacts facts)
    {
        var tags = string.Join(", ", facts.MatchingTags.Select(t => t.Tag));
        var country = Countries.Name(facts.RegionCountry ?? facts.MainCountry, Strings.Language) ?? "";
        return reason switch
        {
            MusicReason.Picked => Tr("Picked in Settings"),
            MusicReason.OwnMusic => _whyShuffle is { } why
                ? Tr("Picked at random from your music folders, not by mood: {0}", why)
                : Tr("Picked at random from your music folders, not by mood"),
            MusicReason.Occasion or MusicReason.Party or MusicReason.Scenery when facts.MatchingShare > 0
                => Tr("Chosen because {0} % of the photos have tags like {1}", (facts.MatchingShare * 100).ToString("0"), tags),
            MusicReason.RegionalParty => Tr("Chosen because these are party photos from {0}", country),
            MusicReason.Region => Tr("Chosen because most photos with a place were taken in {0}", country),
            MusicReason.OldPhotos => Tr("Chosen because these are old photos (around {0})", facts.Year),
            _ => Tr("Default song: no occasion, place or tag of the photos pointed to a special one"),
        };
    }

    private static string PhotoFacts(ChoiceFacts facts)
    {
        var parts = new List<string> { Tr("{0:N0} photos", facts.Photos) };
        if (facts.Year is { } year)
            parts.Add(year.ToString());
        if (Countries.Name(facts.MainCountry, Strings.Language) is { } country)
            parts.Add(country);
        if (facts.TopTags.Count > 0)
            parts.Add(Tr("tags: {0}", string.Join(", ", facts.TopTags.Select(t => $"{t.Tag} {t.Share * 100:0} %"))));
        return Tr("In these photos: {0}", string.Join(" · ", parts));
    }

    /// <summary>Genre, year, rating and length of an own song; theme, mood and length of a built-in one.</summary>
    private string SongDetails(Song song)
    {
        var parts = new List<string>();
        if (song.IsBuiltIn)
        {
            if (!string.IsNullOrWhiteSpace(song.Theme))
                parts.Add(Tr("theme: {0}", song.Theme));
            if (song.Mood.Count > 0)
                parts.Add(Tr("mood: {0}", string.Join(", ", song.Mood.Select(MoodName))));
        }
        else if (song.File is { } path && MusicIndex.GetUsable().FirstOrDefault(t => t.Path == path) is { } track)
        {
            if (!string.IsNullOrWhiteSpace(track.Artist))
                parts.Add(track.Artist);
            parts.Add(Tr("genre: {0}", string.IsNullOrWhiteSpace(track.Genre) ? Tr("unknown") : track.Genre));
            if (track.Year is { } year)
                parts.Add(year.ToString());
            if (track.Rating is > 0 and var stars)
                parts.Add(new string('★', stars));
        }
        if (song.DurationSec > 1)
            parts.Add(Tr("length {0}", Clock(song.DurationSec)));
        return string.Join(" · ", parts);
    }

    private static string Clock(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";

    private static string SongName(string title) => string.IsNullOrWhiteSpace(title) ? Tr("(no title)") : title;

    private static string MoodName(string id) => id switch
    {
        "calm" => Tr("calm"),
        "happy" => Tr("happy"),
        "energetic" => Tr("energetic"),
        "party" => Tr("party"),
        "festive" => Tr("festive"),
        "romantic" => Tr("romantic"),
        "epic" => Tr("epic"),
        "adventure" => Tr("adventure"),
        "playful" => Tr("playful"),
        "nostalgic" => Tr("nostalgic"),
        "sad" => Tr("sad"),
        "mysterious" => Tr("mysterious"),
        "dreamy" => Tr("dreamy"),
        "urban" => Tr("urban"),
        _ => id,
    };

    private static string Shares(IReadOnlyList<MoodShare> shares)
        => shares.Count == 0 ? "–" : string.Join(", ", shares.Select(s => $"{MoodName(s.Mood)} {s.Share * 100:0} %"));

    private static List<string> MoodLines(WhyReport report)
    {
        var lines = new List<string>
        {
            Tr("Photos’ mood: {0}", Shares(report.Photos)),
            Tr("Song mood: {0}", Shares(report.ChosenMoods)),
        };
        if (report.Chosen.Parts is { } p)
        {
            // Points out of 100, as weighted: mood 55, rating 15, year 10, freshness 10, length 10.
            var points = new[] { p.Mood * 55, p.Rating * 15, p.Year * 10, p.Fresh * 10, p.Length * 10 };
            lines.Add(Tr("Score {0} of 100: mood {1}, rating {2}, year {3}, not played lately {4}, length {5}",
                points.Sum().ToString("0"), points[0].ToString("0"), points[1].ToString("0"), points[2].ToString("0"), points[3].ToString("0"), points[4].ToString("0")));
        }
        else
        {
            lines.Add(Tr("Built-in songs are chosen by mood alone: {0} %", (report.Chosen.Fit * 100).ToString("0")));
        }
        if (report.Next.Count > 0)
            lines.Add(Tr("Next best: {0}", string.Join("; ", report.Next.Select(n =>
                $"{SongName(n.Title)} ({(n.Own ? Tr("your music") : Tr("built-in"))}, {n.Fit * 100:0} %)"))));
        return lines;
    }
}
