using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public class ChoiceFactsTests
{
    private static Slide Photo(int year, string country, params string[] tags)
        => new("a.jpg", false, new DateTime(year, 6, 1), Country: country, Tags: tags);

    [Fact]
    public void Lists_the_tags_places_and_year_that_speak_for_a_song()
    {
        var song = new Song("x", "lyria", "x.mp3", "Beach", "t", "c", "l", 100, [], [], ["beach"], null);
        var slides = new[] { Photo(2019, "it", "Places/beach", "sea"), Photo(2019, "IT", "sea"), Photo(2020, "DE") };

        var facts = MusicChooser.Facts(slides, song, "DE");

        Assert.Equal(3, facts.Photos);
        Assert.Equal("sea", facts.TopTags[0].Tag);
        Assert.Equal("beach", Assert.Single(facts.MatchingTags).Tag);
        Assert.Equal(1f / 3, facts.MatchingShare, 3);
        Assert.Equal("IT", facts.MainCountry);
        Assert.Equal("IT", facts.RegionCountry);
        Assert.Equal(2019, facts.Year);
    }

    [Fact]
    public void Works_without_tags_places_or_dates()
    {
        var facts = MusicChooser.Facts([new Slide("a.jpg", false, null)], null, null);

        Assert.Empty(facts.TopTags);
        Assert.Null(facts.MainCountry);
        Assert.Null(facts.Year);
    }
}
