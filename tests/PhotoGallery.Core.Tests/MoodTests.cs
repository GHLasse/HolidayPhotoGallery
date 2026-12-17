using PhotoGallery.Core.Music;

namespace PhotoGallery.Core.Tests;

public sealed class MoodTests
{
    private static MusicTrack Track(string path, int seconds = 200, int rating = 0, int? year = null) =>
        new(path, "root", 1, 1, path, "", "", "", year, seconds, rating, null, MusicSkip.None);

    [Fact]
    public void ShortSongRepeatsToFillOneWindow()
    {
        var w = ClapWindows.Cut([1f, 2f, 3f]);
        var only = Assert.Single(w);
        Assert.Equal(ClapWindows.WindowSamples, only.Length);
        Assert.Equal([1f, 2f, 3f, 1f, 2f], only[..5]);
        Assert.Empty(ClapWindows.Cut([]));
    }

    [Fact]
    public void LongSongGivesFourWindowsAtFixedPlaces()
    {
        var samples = Enumerable.Range(0, 120 * ClapWindows.SampleRate).Select(i => (float)i).ToArray();
        var w = ClapWindows.Cut(samples);
        Assert.Equal(4, w.Count);
        Assert.All(w, x => Assert.Equal(ClapWindows.WindowSamples, x.Length));
        // the centre of the first window sits at 15 % of the song
        Assert.Equal(samples.Length * 0.15, w[0][ClapWindows.WindowSamples / 2], samples.Length * 0.001);
        Assert.True(w[3][0] > w[2][0]);
    }

    [Fact]
    public void ProfilesFitByOverlapAndSurviveStorage()
    {
        var calm = MoodProfile.FromSimilarities([0.9f, 0.1f, 0.1f]);
        var party = MoodProfile.FromSimilarities([0.1f, 0.9f, 0.1f]);
        Assert.Equal(1f, calm.Shares.Sum(), 3);
        Assert.True(MoodProfile.Fit(calm, calm) > 0.99f);
        Assert.True(MoodProfile.Fit(calm, party) < 0.05f);
        Assert.Equal(calm.Shares.Select(s => (float)Math.Round(s * 255) / 255), MoodProfile.FromBytes(calm.ToBytes()).Shares);
        Assert.True(MoodProfile.FromEmbeddings([[3f, 0.2f]], [[1, 0], [0, 1]]).Shares[0] > 0.99f);
    }

    [Fact]
    public void RankPutsTheSongThatFitsFirstAndSkipsSadOnesForHappyPhotos()
    {
        string[] ids = ["calm", "party", "sad"];
        var photos = MoodProfile.FromSimilarities([0.9f, 0.1f, 0.1f]);
        (MusicTrack, MoodProfile)[] songs =
        [
            (Track("party.mp3"), MoodProfile.FromSimilarities([0.1f, 0.9f, 0.1f])),
            (Track("calm.mp3"), MoodProfile.FromSimilarities([0.9f, 0.1f, 0.1f])),
            (Track("sad.mp3"), MoodProfile.FromSimilarities([0.1f, 0.1f, 0.9f])),
            (Track("unknown.mp3"), new MoodProfile([])),
        ];
        var ranked = MoodChooser.Rank(photos, songs, ids, null, 180, null, 1, 10);
        Assert.Equal(["calm.mp3", "party.mp3"], ranked.Select(r => r.Track.Path));
        Assert.True(ranked[0].Fit > 0.99f);
        // sad photos let a sad song through
        var sadPhotos = MoodProfile.FromSimilarities([0.1f, 0.1f, 0.9f]);
        Assert.Equal("sad.mp3", MoodChooser.Rank(sadPhotos, songs, ids, null, 180, null, 1, 10)[0].Track.Path);
    }

    [Fact]
    public void RecentSongsRankLower()
    {
        string[] ids = ["calm", "party"];
        var photos = MoodProfile.FromSimilarities([0.5f, 0.5f]);
        var mood = MoodProfile.FromSimilarities([0.5f, 0.5f]);
        var songs = new[] { (Track("a.mp3"), mood), (Track("b.mp3"), mood) };
        var ranked = MoodChooser.Rank(photos, songs, ids, null, 180, new HashSet<string> { "a.mp3" }, 1, 2);
        Assert.Equal("b.mp3", ranked[0].Track.Path);
    }

    [Fact]
    public void MoodSetReadsThePack()
    {
        var set = MoodSet.Parse("""{"moods":[{"id":"calm","musicPhrase":"calm","vector":[3,4]},{"id":"party","musicPhrase":"p","vector":[0,1]}],"builtInSongs":{"lyria-01":[1,0]}}""");
        Assert.Equal(2, set.Moods.Count);
        Assert.Equal(0.6f, set.Moods[0].Vector[0], 3); // brought to unit length
        Assert.NotEqual("", set.Moods[0].PhotoPrompt);
        Assert.Contains("lyria-01", set.BuiltInSongs.Keys);
        Assert.Empty(MoodSet.Load("/no/such/file.json").Moods);
    }

    [Fact]
    public async Task ScannerSavesMoodsAndEmptyOnesForUnreadableSongs()
    {
        var db = Path.Combine(Path.GetTempPath(), "mood-" + Guid.NewGuid().ToString("N") + ".db");
        using (var index = new MusicIndex(db))
        {
            var good = Track(Path.Combine(Path.GetTempPath(), "good.mp3"));
            var bad = Track(Path.Combine(Path.GetTempPath(), "bad.mp3"));
            index.Save(good);
            index.Save(bad);
            var n = await MoodScanner.ScanAsync(index, (s, _) => [1f, 0f], new FakeDecoder(good.Path));
            Assert.Equal(2, n);
            Assert.Equal([1f, 0f], index.GetMoods()[good.Path]);
            Assert.DoesNotContain(bad.Path, index.GetMoods().Keys);
            Assert.Empty(index.GetWithoutMood()); // the unreadable one isn't tried again
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(db);
    }

    private sealed class FakeDecoder(string readable) : IAudioDecoder
    {
        public Task<float[]?> DecodeAsync(string path, CancellationToken cancel) => DecodeAsync(path, 22050, cancel);

        public Task<float[]?> DecodeAsync(string path, int sampleRate, CancellationToken cancel) =>
            Task.FromResult<float[]?>(path == readable ? new float[sampleRate] : null);
    }

    private static Song BuiltIn(string id) => new(id, "lyria", id + ".mp3", "", id, "", "", 180, [], [], [], null);

    [Fact]
    public void BuiltInSongsAreRankedByMoodAndMergedWithOwnSongs()
    {
        var ids = new[] { "calm", "party", "sad" };
        var photos = MoodProfile.FromSimilarities([0.9f, 0.1f, 0.1f]);
        var calm = MoodProfile.FromSimilarities([0.9f, 0.1f, 0.1f]);
        var party = MoodProfile.FromSimilarities([0.1f, 0.9f, 0.1f]);
        var sad = MoodProfile.FromSimilarities([0.1f, 0.1f, 0.9f]);
        var built = MoodChooser.RankBuiltIn(photos, [(BuiltIn("b-party"), party), (BuiltIn("b-calm"), calm), (BuiltIn("b-sad"), sad)], ids, 1, 10);
        Assert.Equal("b-calm", built[0].Song.Id);
        Assert.DoesNotContain(built, b => b.Song.Id == "b-sad"); // sad songs only for sad or nostalgic photos
        var own = new[] { (OwnMusic.ToSong(Track("own-party")), 0.2f), (OwnMusic.ToSong(Track("own-calm")), 0.95f) };
        var merged = MoodChooser.Merge(own, built, 3);
        Assert.Equal("b-calm", merged[0].Id); // the better fit leads, whichever source it comes from
        Assert.Equal("folder:own-calm", merged[1].Id);
        Assert.Equal(3, merged.Count);
    }

    [Fact]
    public void WhyReportListsPhotoMoodsChosenSongPartsAndNextBest()
    {
        string[] ids = ["calm", "party", "sad"];
        var photos = MoodProfile.FromSimilarities([0.9f, 0.1f, 0.1f]);
        (MusicTrack, MoodProfile)[] songs =
        [
            (Track("party.mp3", rating: 5), MoodProfile.FromSimilarities([0.1f, 0.9f, 0.1f])),
            (Track("calm.mp3", rating: 4), MoodProfile.FromSimilarities([0.9f, 0.1f, 0.1f])),
        ];
        var scored = MoodChooser.RankScored(photos, songs, ids, null, 180, new HashSet<string> { "party.mp3" }, 1, 10);
        Assert.Equal(MoodChooser.Rank(photos, songs, ids, null, 180, new HashSet<string> { "party.mp3" }, 1, 10).Select(r => r.Track.Path), scored.Select(r => r.Track.Path));
        Assert.Equal(0.8, scored[0].Parts.Rating, 3);
        Assert.Equal(0, scored.Single(r => r.Track.Path == "party.mp3").Parts.Fresh);
        var entries = scored.Select(r => new WhyEntry(r.Track.Title, true, r.Fit, r.Parts, r.Mood)).ToList();
        var report = WhyReport.Build(photos, ids, entries)!;
        Assert.Equal("calm", report.Photos[0].Mood);
        Assert.Equal("calm.mp3", report.Chosen.Title);
        Assert.Equal("calm", report.ChosenMoods[0].Mood);
        Assert.Equal(["party.mp3"], report.Next.Select(n => n.Title));
        Assert.Null(WhyReport.Build(photos, ids, []));
    }

    [Fact]
    public void WhyReportLeavesOutTinySharesAndShowsAtMostFourMoods()
    {
        string[] ids = ["a", "b", "c", "d", "e", "f"];
        var top = WhyReport.Top(new MoodProfile([0.5f, 0.02f, 0.1f, 0.1f, 0.1f, 0.18f]), ids);
        Assert.Equal(["a", "f", "c", "d"], top.Select(t => t.Mood));
    }
}
