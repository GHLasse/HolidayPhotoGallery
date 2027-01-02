using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public class SongNamesTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "music");

    private static MusicTrack Track(string title, string artist = "", string album = "", string folder = "", string genre = "")
        => new(Path.Combine(Root, folder, title + ".mp3"), Root, 1, 1, title, artist, album, genre, null, 200, 0, null, MusicSkip.None);

    private static IReadOnlyList<Slide> Trip(string city, string country, params string[] tags)
        => Enumerable.Range(0, 10).Select(i => new Slide($"{i}.jpg", false, Place: new SlidePlace(0, 0, city, null, city), Country: country, Tags: tags)).ToList();

    private static NameMatch? Match(IReadOnlyList<Slide> slides, MusicTrack track, string home = "DE")
        => SongNames.Find(ShowSubjects.Of(slides, home), [track]).Values.SingleOrDefault();

    [Theory]
    [InlineData("One Night in Beijing")]
    [InlineData("Peking bei Nacht")]
    [InlineData("北京欢迎你")]
    public void CityIsFoundInAnyLanguage(string title)
        => Assert.Equal(ShowSubjects.CityBoost, Match(Trip("Beijing", "CN"), Track(title))!.Boost);

    [Fact]
    public void ThemeFromTags()
    {
        var match = Match(Trip("Arusha", "TZ", "Animals/Elephant"), Track("The Lion Sleeps Tonight"))!;
        Assert.Equal("safari", match.Theme);
        Assert.Equal(1, match.Share);
    }

    [Fact]
    public void WholeWordsOnly()
        => Assert.Null(Match(Trip("Arusha", "TZ", "Animals/Lion"), Track("A Million Reasons")));

    [Fact]
    public void StateNameAndContinent()
    {
        Assert.Equal(ShowSubjects.CountryBoost, Match(Trip("Mobile", "US"), Track("Sweet Home Alabama"))!.Boost);
        Assert.Equal(ShowSubjects.RegionBoost, Match(Trip("Nairobi", "KE"), Track("Oh Africa"))!.Boost);
    }

    [Fact]
    public void HomeCountryGivesNoBoost()
        => Assert.Null(Match(Trip("Bonn", "DE"), Track("German Sparkle"), home: "DE"));

    [Fact]
    public void ArtistAndLiveAdditionsAreLeftOut()
    {
        Assert.Null(Match(Trip("Chicago", "US"), Track("Saturday in the Park", artist: "Chicago")));
        Assert.Null(Match(Trip("Chicago", "US"), Track("Chicago - Saturday")));
        Assert.Null(Match(Trip("Paris", "FR"), Track("Creep (Live in Paris)")));
        Assert.Null(Match(Trip("Paris", "FR"), Track("Creep - Live at Paris")));
    }

    [Fact]
    public void FolderCountsAsTitleAndAlbumHalf()
    {
        var folder = Match(Trip("Nairobi", "KE"), Track("Waka Waka", folder: "Africa"))!;
        Assert.Equal((NameWhere.Folder, ShowSubjects.RegionBoost), (folder.Where, folder.Boost));
        var album = Match(Trip("Beijing", "CN"), Track("Song", album: "Beijing Nights"))!;
        Assert.Equal((NameWhere.Album, ShowSubjects.CityBoost / 2), (album.Where, album.Boost));
    }

    [Fact]
    public void SmallShareOfPhotosGivesNothing()
    {
        var slides = Trip("Rome", "IT").Concat(Trip("Beijing", "CN").Take(2)).ToList();
        Assert.Null(Match(slides, Track("Beijing")));
    }

    private static (Song, float) Own(string name, float fit) => (OwnMusic.ToSong(Track(name)), fit);

    private static readonly IReadOnlyDictionary<string, NameMatch> Named = new Dictionary<string, NameMatch>
    {
        [OwnMusic.ToSong(Track("named")).Id] = new("Beijing", NameWhere.Title, 0.3, 1),
    };

    [Fact]
    public void NamedSongOpensWhenItsFitIsCloseEnough()
    {
        var ranked = SongNames.Boost([Own("named", 0.4f), Own("a", 0.8f), Own("b", 0.75f)], [], Named);
        for (var seed = 0; seed < 20; seed++)
        {
            var order = SongNames.Order(ranked, [], new Random(seed), []);
            Assert.Equal("named", order[0].Title);
            Assert.Equal(3, order.Count);
            Assert.True(SongNames.OpensByName(order, ranked, [], Named));
        }
    }

    [Fact]
    public void PoorMoodGetsNoBoost()
    {
        var ranked = SongNames.Boost([Own("named", 0.2f), Own("a", 0.4f)], [], Named);
        Assert.Equal("a", ranked[0].Song.Title);
        Assert.DoesNotContain(ranked, r => r.Named);
    }

    [Fact]
    public void NamedSongsGoToTheFrontOfAShuffle()
    {
        var plan = new MusicPlan([Own("a", 0).Item1, Own("named", 0).Item1], MusicReason.OwnMusic);
        var front = SongNames.AtFront(plan, [Own("named", 0).Item1], new Random(1), []);
        Assert.Equal(["named", "a"], front.Tracks.Select(s => s.Title));
        Assert.True(front.OpensByName);
    }
}
