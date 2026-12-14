using PhotoGallery.Core.Music;

namespace PhotoGallery.Core.Tests;

public sealed class MusicIndexTests : IDisposable
{
    private readonly TempFolder _root = new();

    public void Dispose() => _root.Dispose();

    /// <summary>A silent mono 8 kHz 8-bit WAV of the given length, so length and tags can be tested without real songs.</summary>
    private string Wav(string relative, int seconds, Action<ATL.Track>? tag = null)
    {
        var path = Path.GetFullPath(Path.Combine(_root.Path, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[8000 * seconds];
        Array.Fill(data, (byte)128);
        using (var file = File.Create(path))
        using (var w = new BinaryWriter(file))
        {
            w.Write("RIFF"u8.ToArray());
            w.Write(36 + data.Length);
            w.Write("WAVEfmt "u8.ToArray());
            w.Write(16);
            w.Write((short)1);
            w.Write((short)1);
            w.Write(8000);
            w.Write(8000);
            w.Write((short)1);
            w.Write((short)8);
            w.Write("data"u8.ToArray());
            w.Write(data.Length);
            w.Write(data);
        }
        if (tag is not null)
        {
            var track = new ATL.Track(path);
            tag(track);
            track.Save();
        }
        return path;
    }

    [Theory]
    [InlineData("Podcast", true)]
    [InlineData("Audiobook", true)]
    [InlineData("Hörbuch", true)]
    [InlineData("Spoken Word", true)]
    [InlineData("(101)", true)]
    [InlineData("Rock", false)]
    [InlineData("Drama Rock", true)] // a whole word, like the rest
    [InlineData("Dramatic Score", false)]
    [InlineData("", false)]
    public void Spoken_word_genres_are_recognised_by_whole_words(string genre, bool speech) =>
        Assert.Equal(speech, MusicFilter.IsSpeechGenre(genre));

    [Theory]
    [InlineData("Podcasts", true)]
    [InlineData("Artist\\Hörbücher\\Krimi", true)]
    [InlineData("Artist/Audiobooks", true)]
    [InlineData("Artist\\Album", false)]
    [InlineData("", false)]
    public void Folders_named_like_podcast_folders_are_left_out(string folder, bool speech) =>
        Assert.Equal(speech, MusicFilter.IsSpeechFolder(folder));

    [Theory]
    [InlineData(59, 0, "Rock", MusicSkip.TooShort)]
    [InlineData(60, 0, "Rock", MusicSkip.None)]
    [InlineData(720, 0, "Rock", MusicSkip.None)]
    [InlineData(721, 0, "Rock", MusicSkip.TooLong)]
    [InlineData(200, 1, "Rock", MusicSkip.OneStar)]
    [InlineData(200, 2, "Rock", MusicSkip.None)]
    [InlineData(200, 5, "Podcast", MusicSkip.SpeechGenre)]
    [InlineData(200, 0, "", MusicSkip.None)]
    public void Length_rating_and_genre_decide_what_is_a_song(int seconds, int stars, string genre, MusicSkip expected) =>
        Assert.Equal(expected, MusicFilter.Classify("a.mp3", "", genre, seconds, stars));

    [Fact]
    public void Copy_protected_files_are_listed_but_never_used() =>
        Assert.Equal(MusicSkip.Protected, MusicFilter.Classify("song.m4p", "", "Pop", 200, 0));

    [Theory]
    [InlineData(0f, 0)]
    [InlineData(0.2f, 1)]
    [InlineData(0.4f, 2)]
    [InlineData(0.6f, 3)]
    [InlineData(0.8f, 4)]
    [InlineData(1f, 5)]
    public void Popularity_becomes_stars(float popularity, int stars) =>
        Assert.Equal(stars, MusicTagReader.StarsOf(popularity));

    [Fact]
    public void Walk_finds_music_files_but_not_in_dot_folders_or_the_recycle_bin()
    {
        var a = Wav("Artist/Album/a.wav", 70);
        var b = Wav("b.wav", 70);
        Wav(".hidden/c.wav", 70);
        Wav("$RECYCLE.BIN/d.wav", 70);
        File.WriteAllText(Path.Combine(_root.Path, "cover.jpg"), "x");
        Assert.Equal(new[] { a, b }.Order().ToArray(), MusicWalk.Enumerate(_root.Path).Order().ToArray());
    }

    [Fact]
    public async Task Scan_reads_length_and_leaves_out_podcasts_and_short_files()
    {
        Wav("Band/song.wav", 90);
        Wav("Band/jingle.wav", 5);
        Wav("Podcasts/episode.wav", 120);
        using var index = new MusicIndex(Path.Combine(_root.Path, "music.db"));
        await MusicScanner.ScanAsync(index, [_root.Path]);

        var all = index.GetAll().ToDictionary(t => Path.GetFileName(t.Path));
        Assert.Equal(MusicSkip.None, all["song.wav"].Skip);
        Assert.InRange(all["song.wav"].Seconds, 89, 90);
        Assert.Equal(MusicSkip.TooShort, all["jingle.wav"].Skip);
        Assert.Equal(MusicSkip.SpeechFolder, all["episode.wav"].Skip);
        Assert.Equal((1, 2, 3), index.GetCounts());
        Assert.Equal(["song.wav"], index.GetUsable().Select(t => Path.GetFileName(t.Path)).ToArray());
    }

    [Fact]
    public async Task Scan_reads_tags_and_genre_can_leave_a_song_out()
    {
        Wav("one.wav", 90, t => { t.Title = "Sunny Day"; t.Artist = "The Band"; t.Album = "Summer"; t.Genre = "Pop"; t.Year = 2019; });
        Wav("two.wav", 90, t => { t.Title = "Episode 12"; t.Genre = "Podcast"; });
        using var index = new MusicIndex(Path.Combine(_root.Path, "music.db"));
        await MusicScanner.ScanAsync(index, [_root.Path]);

        var one = index.GetAll().Single(t => t.Path.EndsWith("one.wav"));
        Assert.Equal("Sunny Day", one.Title);
        Assert.Equal("The Band", one.Artist);
        Assert.Equal("Summer", one.Album);
        Assert.Equal(2019, one.Year);
        Assert.Equal(MusicSkip.SpeechGenre, index.GetAll().Single(t => t.Path.EndsWith("two.wav")).Skip);
    }

    [Fact]
    public async Task A_second_scan_reads_only_new_and_changed_files_and_forgets_deleted_ones()
    {
        var a = Wav("a.wav", 90);
        var b = Wav("b.wav", 90);
        using var index = new MusicIndex(Path.Combine(_root.Path, "music.db"));
        var first = await MusicScanner.ScanAsync(index, [_root.Path]);
        Assert.Equal(2, first.ToRead.Count);

        var second = await MusicScanner.ScanAsync(index, [_root.Path]);
        Assert.Empty(second.ToRead);
        Assert.Equal(2, second.Unchanged);

        File.Delete(a);
        var c = Wav("c.wav", 90);
        File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddDays(-3));
        var third = await MusicScanner.ScanAsync(index, [_root.Path]);
        Assert.Equal([b, c], third.ToRead.Select(r => r.Path).Order().ToArray());
        Assert.Equal([a], third.ToRemove);
        Assert.Equal(2, index.GetCounts().Total);
    }

    [Fact]
    public async Task A_folder_no_longer_chosen_leaves_the_index_and_an_unplugged_one_stays()
    {
        var other = Path.Combine(_root.Path, "Other");
        Wav("Mine/a.wav", 90);
        Wav("Other/b.wav", 90);
        using var index = new MusicIndex(Path.Combine(_root.Path, "music.db"));
        var mine = Path.Combine(_root.Path, "Mine");
        await MusicScanner.ScanAsync(index, [mine, other]);
        Assert.Equal(2, index.GetCounts().Total);

        // A chosen folder that can't be reached keeps its songs.
        var gone = Path.Combine(_root.Path, "Unplugged");
        var fake = MusicTagReader.Read(Wav("Mine/a.wav", 90), gone);
        index.Save(fake with { Path = Path.Combine(gone, "x.wav") });
        await MusicScanner.ScanAsync(index, [mine, other, gone]);
        Assert.Equal(3, index.GetCounts().Total);

        // Not chosen any more: gone from the index, the files stay.
        await MusicScanner.ScanAsync(index, [mine]);
        Assert.Equal(1, index.GetCounts().Total);
        Assert.True(File.Exists(Path.Combine(other, "b.wav")));
    }

    [Fact]
    public async Task A_file_that_cant_be_read_is_listed_as_unreadable_and_not_tried_again()
    {
        var bad = Path.Combine(_root.Path, "broken.mp3");
        File.WriteAllText(bad, "not audio at all");
        using var index = new MusicIndex(Path.Combine(_root.Path, "music.db"));
        await MusicScanner.ScanAsync(index, [_root.Path]);
        var track = Assert.Single(index.GetAll());
        Assert.False(track.IsUsable);
        Assert.Empty((await MusicScanner.ScanAsync(index, [_root.Path])).ToRead);
    }

    [Fact]
    public async Task The_scan_waits_for_its_turn_before_each_file()
    {
        Wav("a.wav", 90);
        Wav("b.wav", 90);
        using var index = new MusicIndex(Path.Combine(_root.Path, "music.db"));
        var turns = 0;
        var seen = new List<(int, int)>();
        await MusicScanner.ScanAsync(index, [_root.Path], () => { turns++; return Task.FromResult<IDisposable?>(null); }, (n, t) => seen.Add((n, t)));
        Assert.Equal(2, turns);
        Assert.Equal([(1, 2), (2, 2)], seen);
    }

    [Fact]
    public void The_library_source_gives_the_songs_of_the_index()
    {
        using var index = new MusicIndex(Path.Combine(_root.Path, "music.db"));
        index.Save(new MusicTrack("a.mp3", "r", 1, 1, "A", "", "", "", null, 200, 0, 120, MusicSkip.None));
        index.Save(new MusicTrack("b.mp3", "r", 1, 1, "B", "", "", "", null, 20, 0, null, MusicSkip.TooShort));
        var source = new MusicLibrarySource(index);
        Assert.Equal(["a.mp3"], source.GetTracks().Select(t => t.Path).ToArray());
        Assert.Equal(120, source.GetTracks()[0].Bpm);
    }

    [Fact]
    public void The_index_is_only_a_cache_that_can_be_deleted_and_rebuilt()
    {
        var db = Path.Combine(_root.Path, "music.db");
        using (var index = new MusicIndex(db))
            index.Save(new MusicTrack("a.mp3", "r", 1, 1, "A", "", "", "", null, 200, 0, null, MusicSkip.None));
        using (var again = new MusicIndex(db))
            Assert.Equal(1, again.GetCounts().Total);
        File.Delete(db);
        using var fresh = new MusicIndex(db);
        Assert.Equal(0, fresh.GetCounts().Total);
    }
}
