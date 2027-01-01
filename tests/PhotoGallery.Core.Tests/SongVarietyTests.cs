using PhotoGallery.Core.Music;

namespace PhotoGallery.Core.Tests;

public class SongVarietyTests
{
    private static Song S(string id) => new(id, MusicSources.Folder, id, "", id, "", "", 180, [], [], [], null);

    [Fact]
    public void MatchingSongsTakeTurnsAndWeakOnesStayBehind()
    {
        (Song, float)[] ranked = [(S("a"), 0.8f), (S("b"), 0.78f), (S("c"), 0.75f), (S("d"), 0.74f), (S("e"), 0.72f), (S("weak"), 0.4f)];
        var openers = new List<string>();
        var random = new Random(1);
        for (var show = 0; show < 5; show++)
        {
            var order = SongVariety.Order(ranked, random, openers);
            Assert.Equal("weak", order[^1].Id);
            openers.Add(order[0].Id);
        }
        Assert.Equal(5, openers.Distinct().Count());
        Assert.Equal(openers[0], SongVariety.Order(ranked, random, openers)[0].Id);
    }

    [Fact]
    public void WithFewCloseSongsTheNextBestJoin()
    {
        (Song, float)[] ranked = [(S("a"), 0.8f), (S("b"), 0.65f), (S("c"), 0.3f)];
        var firsts = Enumerable.Range(0, 40).Select(seed => SongVariety.Order(ranked, new Random(seed), [])[0].Id).Distinct().Order();
        Assert.Equal(["a", "b"], firsts);
    }
}
