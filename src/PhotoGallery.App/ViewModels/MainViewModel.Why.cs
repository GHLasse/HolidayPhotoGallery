using PhotoGallery.Core.Music;
using static PhotoGallery.Core.Localization.Strings;

namespace PhotoGallery.App.ViewModels;

/// <summary>The "why this song" note of a slideshow (Settings › Slideshow, off by default).</summary>
public sealed partial class MainViewModel
{
    /// <summary>How the last <see cref="MusicFor"/> chose by mood; null when it did not.</summary>
    private WhyReport? _why;

    /// <summary>The note for the show that plays this plan; null when the setting is off or no music plays.</summary>
    public string? WhySongText(MusicPlan plan)
    {
        if (!SlideshowWhySong || plan.First is not { } first)
            return null;
        var text = _why is { } report ? WhyText(report) : WhyTextOf(first, plan.Reason);
        App.Trace("why this song: " + text.Replace("\n", " | "));
        return text;
    }

    internal static string WhyTextOf(Song first, MusicReason reason)
    {
        var how = reason switch
        {
            MusicReason.Picked => Tr("picked in Settings"),
            MusicReason.OwnMusic => Tr("from your music folders, shuffled"),
            _ => Tr("chosen from the places and tags of the photos"),
        };
        return Tr("Song: {0}", SongName(first.Title)) + "\n" + how;
    }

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

    internal static string WhyText(WhyReport report)
    {
        var lines = new List<string>
        {
            Tr("Song: {0} ({1})", SongName(report.Chosen.Title), report.Chosen.Own ? Tr("your music") : Tr("built-in")),
            Tr("Photos: {0}", Shares(report.Photos)),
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
        return string.Join("\n", lines);
    }
}
