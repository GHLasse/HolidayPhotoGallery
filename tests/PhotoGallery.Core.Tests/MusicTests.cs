using PhotoGallery.Core.Music;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public sealed class MusicTests
{
    private static Song Track(string id, string? role = null, string[]? countries = null, string[]? tags = null, bool pending = false) =>
        new(id, MusicSources.Lyria, id + ".mp3", id, id, "x", "x", 180, [], countries ?? [], tags ?? [], role, pending);

    private static readonly Song[] Songs =
    [
        Track("japan", countries: ["JP"], tags: ["temple", "garden"]),
        Track("india", countries: ["IN"]),
        Track("india-party", MusicRoles.Party, ["IN"], ["party", "wedding", "festival"]),
        Track("party", MusicRoles.Party, tags: ["party", "club"]),
        Track("kids", MusicRoles.Kids, tags: ["birthday", "Geburtstag"]),
        Track("wedding", MusicRoles.Wedding, tags: ["wedding", "Hochzeit"]),
        Track("winter", MusicRoles.Winter, tags: ["snow", "christmas"]),
        Track("remember", MusicRoles.Remembering, tags: ["memorial"]),
        Track("beach", tags: ["beach", "sea"]),
        Track("mountain", tags: ["mountains", "hiking"]),
        Track("general", MusicRoles.Fallback),
        Track("old", MusicRoles.OldPhotos),
        Track("pending", tags: ["beach", "sea"], pending: true),
        Track("future", MusicRoles.Fallback) with { File = null },
    ];

    private static Slide S(string? country = null, string[]? tags = null, DateTime? taken = null) =>
        new("p.jpg", false, taken, Country: country, Tags: tags);

    private static MusicPlan Choose(IReadOnlyList<Slide> slides, string? home = "DE", int seed = 0) =>
        MusicChooser.Choose(slides, Songs, t => t.File is not null, home, seed, new DateTime(2026, 12, 1));

    [Fact]
    public void OccasionTagsBeatPlaces()
    {
        var plan = Choose([S("JP", ["Wedding"]), S("JP", ["Places/Wedding venue"]), S("JP"), S("JP")]);
        Assert.Equal("wedding", plan.First!.Id);
        Assert.Equal(MusicReason.Occasion, plan.Reason);
    }

    [Fact]
    public void GermanOccasionTagsAndSubstringsMatch()
    {
        var plan = Choose([S(tags: ["Familie/Hochzeit"]), S()]);
        Assert.Equal("wedding", plan.First!.Id);
    }

    [Fact]
    public void ARareOccasionTagDoesNotCount()
    {
        var slides = new[] { S("JP", ["snow"]) }.Concat(Enumerable.Range(0, 9).Select(_ => S("JP"))).ToList();
        Assert.Equal("japan", Choose(slides).First!.Id);
    }

    [Fact]
    public void AFewOccasionPhotosDoNotDecideALongTrip()
    {
        // A year in Africa: a third of the photos are from a birthday party, but the trip is months long.
        var start = new DateTime(2025, 1, 1);
        var slides = Enumerable.Range(0, 30)
            .Select(i => S("KE", i % 3 == 0 ? ["birthday"] : [], start.AddDays(i * 12))).ToList();
        var long_ = MusicChooser.Choose(slides, Songs.Append(Track("africa", countries: ["KE"])), t => t.File is not null, "DE", 0, new DateTime(2026, 12, 1));
        Assert.Equal("africa", long_.First!.Id);
        Assert.Equal(MusicReason.Region, long_.Reason);
        // The same share on a weekend is a birthday.
        var weekend = slides.Select((s, i) => s with { Taken = start.AddHours(i) }).ToList();
        Assert.Equal("kids", Choose(weekend).First!.Id);
        // A long trip that really is mostly a wedding still gets the wedding song.
        var wedding = Enumerable.Range(0, 10).Select(i => S("IN", ["wedding"], start.AddDays(i * 5))).ToList();
        Assert.Equal("wedding", Choose(wedding).First!.Id);
    }

    [Fact]
    public void PartyTakesTheRegionalSongWhenThereIsOne()
    {
        var slides = Enumerable.Range(0, 4).Select(_ => S("IN", ["party"])).ToList();
        var plan = Choose(slides);
        Assert.Equal("india-party", plan.First!.Id);
        Assert.Equal(MusicReason.RegionalParty, plan.Reason);
    }

    [Fact]
    public void PartyElsewhereTakesTheGeneralPartySong()
    {
        var plan = Choose([S("FR", ["party"]), S("FR", ["club"]), S("FR")]);
        Assert.Equal(MusicReason.Party, plan.Reason);
        Assert.Contains(plan.First!.Id, new[] { "party", "india-party" });
        Assert.Equal("party", plan.First.Id);
    }

    [Fact]
    public void RegionNeedsFortyPercentOfPlacedPhotosAndSkipsHome()
    {
        Assert.Equal("japan", Choose([S("JP"), S("JP"), S("FR")]).First!.Id);
        Assert.Equal(MusicReason.Region, Choose([S("JP"), S("JP"), S("FR")]).Reason);
        // spread over many countries: no region, falls through to the fallback
        Assert.Equal("general", Choose([S("JP"), S("FR"), S("IT"), S("ES"), S("PT")]).First!.Id);
        // home country: no regional song, the general one plays
        Assert.Equal("general", Choose([S("DE"), S("DE")], "DE").First!.Id);
    }

    [Fact]
    public void ScenerySongFollowsTags()
    {
        var plan = Choose([S(tags: ["sea"]), S(tags: ["Auto/Beach"]), S(tags: ["mountains"]), S()]);
        Assert.Equal("beach", plan.First!.Id);
        Assert.Equal(MusicReason.Scenery, plan.Reason);
    }

    [Fact]
    public void PendingAndMissingSongsAreNeverPlayed()
    {
        var plan = Choose([S(tags: ["beach"]), S(tags: ["sea"])]);
        Assert.DoesNotContain(plan.Tracks, t => t.Id is "pending" or "future");
    }

    [Fact]
    public void OldPhotosGetTheOldPhotosSong()
    {
        var plan = Choose([S(taken: new DateTime(1995, 6, 1)), S(taken: new DateTime(1996, 6, 1))]);
        Assert.Equal("old", plan.First!.Id);
    }

    [Fact]
    public void FallbackRotatesWithTheSeedButIsStable()
    {
        Song[] two = [Track("a", MusicRoles.Fallback), Track("b", MusicRoles.Fallback)];
        var slides = new[] { S() };
        string First(int seed) => MusicChooser.Choose(slides, two, _ => true, null, seed).First!.Id;
        Assert.Equal(First(3), First(3));
        Assert.NotEqual(First(0), First(1));
    }

    [Fact]
    public void NothingAvailableGivesNoMusic()
    {
        Assert.Empty(MusicChooser.Choose([S()], Songs, _ => false).Tracks);
        Assert.Empty(MusicChooser.Choose([], Songs, _ => true).Tracks);
    }

    [Fact]
    public void CatalogueReadsTheJsonAndToleratesNullFiles()
    {
        const string json = """
            {"version":1,"tracks":[
              {"id":"a","source":"lyria","file":"a.mp3","theme":"T","title":"Ti","composer":"C","licence":"L","durationSec":12.5,
               "mood":["calm"],"countries":["JP"],"tags":["temple"],"role":null},
              {"id":"b","source":"public-domain","file":null,"theme":"T","title":"Ti","role":"fallback","pending":true}]}
            """;
        var tracks = MusicCatalogue.Parse(json);
        Assert.Equal(2, tracks.Count);
        Assert.Equal(["JP"], tracks[0].Countries);
        Assert.Null(tracks[1].File);
        Assert.True(tracks[1].Pending);
        Assert.Equal(MusicRoles.Fallback, tracks[1].Role);
    }

    [Fact]
    public void ShippedSongListIsConsistent()
    {
        var dir = AppContext.BaseDirectory;
        for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
        {
            var folder = Path.Combine(d.FullName, "src", "PhotoGallery.App", "Assets", "music");
            if (!File.Exists(Path.Combine(folder, "tracks.json")))
                continue;
            var tracks = MusicCatalogue.Load(folder).Tracks;
            Assert.NotEmpty(tracks);
            Assert.Equal(tracks.Count, tracks.Select(t => t.Id).Distinct().Count());
            var catalogue = MusicCatalogue.Load(folder);
            // The MP3 files come from the music-pack release (scripts/Get-Music.ps1): all there, or none (e.g. on Linux CI).
            if (Directory.EnumerateFiles(folder, "*.mp3").Any())
            {
                foreach (var t in tracks.Where(t => t.File is not null && !t.Pending))
                    Assert.NotNull(catalogue.PathOf(t));
            }
            Assert.All(tracks, t => Assert.False(string.IsNullOrWhiteSpace(t.Licence)));
            return;
        }
        Assert.Fail("tracks.json not found");
    }
}

public sealed class OwnMusicTests
{
    private static MusicTrack Own(string path, int seconds = 200) =>
        new(path, "root", 1, 1, Path.GetFileNameWithoutExtension(path), "Artist", "Album", "Pop", 2020, seconds, 0, null, MusicSkip.None);

    [Fact]
    public void Own_songs_become_slideshow_songs_with_their_file_as_identity()
    {
        var song = OwnMusic.ToSong(Own("E:\\Music\\a.m4a"));
        Assert.False(song.IsBuiltIn);
        Assert.Equal("E:\\Music\\a.m4a", song.File);
        Assert.Equal("folder:E:\\Music\\a.m4a", song.Id);
        Assert.Equal("Artist", song.Composer);
        Assert.Equal(200, song.DurationSec);
    }

    [Fact]
    public void The_plan_is_shuffled_by_the_seed_and_skips_missing_files()
    {
        var songs = Enumerable.Range(0, 100).Select(i => Own($"song{i}.mp3")).ToList();
        var a = OwnMusic.Plan(songs, 1, _ => true);
        var b = OwnMusic.Plan(songs, 1, _ => true);
        var c = OwnMusic.Plan(songs, 2, _ => true);
        Assert.Equal(OwnMusic.Candidates, a.Tracks.Count);
        Assert.Equal(a.Tracks.Select(t => t.Id), b.Tracks.Select(t => t.Id));
        Assert.NotEqual(a.Tracks.Select(t => t.Id), c.Tracks.Select(t => t.Id));
        Assert.Equal(MusicReason.OwnMusic, a.Reason);
        var missing = OwnMusic.Plan(songs, 1, path => path == "song7.mp3");
        Assert.Equal(["folder:song7.mp3"], missing.Tracks.Select(t => t.Id));
        Assert.Empty(OwnMusic.Plan([], 1, _ => true).Tracks);
        Assert.Empty(OwnMusic.Plan(songs, 1, _ => false).Tracks);
    }

    [Fact]
    public void Built_in_songs_keep_what_they_really_fit()
    {
        Assert.True(OwnMusic.BuiltInFits(MusicReason.Occasion));
        Assert.True(OwnMusic.BuiltInFits(MusicReason.Region));
        Assert.True(OwnMusic.BuiltInFits(MusicReason.RegionalParty));
        Assert.False(OwnMusic.BuiltInFits(MusicReason.Scenery));
        Assert.False(OwnMusic.BuiltInFits(MusicReason.Fallback));
        Assert.False(OwnMusic.BuiltInFits(MusicReason.OldPhotos));
    }

    [Fact]
    public void The_catalogue_finds_an_own_song_by_its_full_path()
    {
        var file = Path.Combine(Path.GetTempPath(), "own-song-" + Guid.NewGuid().ToString("N") + ".mp3");
        File.WriteAllBytes(file, [0]);
        try
        {
            var catalogue = new MusicCatalogue(Path.GetTempPath() + "elsewhere", []);
            Assert.Equal(file, catalogue.PathOf(OwnMusic.ToSong(Own(file))));
            Assert.Null(catalogue.PathOf(OwnMusic.ToSong(Own(file + ".gone"))));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
