using System.Globalization;
using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public class TitleCardTests
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-GB");

    private static Song SongOf(string source, string composer) =>
        new("x", source, "x.mp3", "t", "Pond", composer, "", 100, [], [], [], null);

    [Fact]
    public void The_title_is_a_fifth_to_two_fifths_of_the_display_wide()
    {
        Assert.Equal(384, TitleCards.TitleWidth(200, 1920));  // short: scaled up to a fifth
        Assert.Equal(500, TitleCards.TitleWidth(500, 1920));  // in between: as it is
        Assert.Equal(768, TitleCards.TitleWidth(1500, 1920)); // long: at most two fifths (it wraps)
    }

    [Fact]
    public void Dates_one_day_one_month_one_year_and_across_years()
    {
        Assert.Equal("12 March 2024", TitleCards.DateText([new DateTime(2024, 3, 12, 9, 0, 0), new DateTime(2024, 3, 12, 18, 0, 0)], En));
        Assert.Equal("3–7 March 2024", TitleCards.DateText([new DateTime(2024, 3, 3), new DateTime(2024, 3, 7)], En));
        Assert.Equal("28 Feb – 3 Mar 2024", TitleCards.DateText([new DateTime(2024, 2, 28), new DateTime(2024, 3, 3)], En));
        Assert.Equal("28 Dec 2023 – 3 Jan 2024", TitleCards.DateText([new DateTime(2023, 12, 28), new DateTime(2024, 1, 3)], En));
        Assert.Null(TitleCards.DateText([], En));
    }

    [Fact]
    public void Strays_do_not_stretch_a_long_show()
    {
        var dates = Enumerable.Range(0, 100).Select(i => new DateTime(2024, 5, 1).AddHours(i)).ToList();
        dates.Add(new DateTime(2010, 1, 1));
        Assert.StartsWith("1–5 May 2024", TitleCards.DateText(dates, En));
    }

    [Fact]
    public void Composer_only_for_public_domain_and_own_songs()
    {
        Assert.Equal("Pond", TitleCards.SongText(SongOf(MusicSources.Lyria, "Google Lyria")));
        Assert.Equal("Pond · Kevin MacLeod", TitleCards.SongText(SongOf(MusicSources.PublicDomain, "Kevin MacLeod")));
        Assert.Equal("Pond · Me", TitleCards.SongText(SongOf(MusicSources.Folder, "Me")));
        Assert.Equal("Pond", TitleCards.SongText(SongOf(MusicSources.Folder, "")));
        Assert.Null(TitleCards.SongText(null));
    }

    [Fact]
    public void Card_uses_the_name_else_describes_the_tags_and_picks_a_photo()
    {
        var slides = Enumerable.Range(0, 5).Select(i => new Slide($"p{i}.jpg", false, new DateTime(2024, 3, 1 + i),
            Tags: ["beach", "Auto/sunset", "a/b"])).ToList();
        var named = TitleCards.Build(slides, " Greece ", null, null, En)!;
        Assert.Equal("Greece", named.Title);
        Assert.Equal("1–5 March 2024", named.Dates);
        Assert.Equal("p2.jpg", named.CoverPath);
        Assert.Null(named.Song);
        var described = TitleCards.Build(slides, null, null, null, En)!;
        Assert.Contains("Beach", described.Title);
        Assert.Contains("sunset", described.Title);
        Assert.DoesNotContain("a/b", described.Title);
    }

    [Fact]
    public void No_name_and_no_tags_gives_no_card()
    {
        Assert.Null(TitleCards.Build([new Slide("a.jpg", false)], null, null, null, En));
        Assert.Null(TitleCards.Build([], "X", null, null, En));
    }
}
