using PhotoGallery.Core.Metadata;
using PhotoGallery.Core.Tagging;

namespace PhotoGallery.Core.Tests;

public sealed class TagPacksTests
{
    private static TagPacks.Pack Pack(string key) => TagPacks.All.Single(p => p.Key == key);

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Every_word_is_in_only_one_pack(string language)
    {
        // Two labels with the same word split the model's vote, so no word may come twice.
        var leaves = TagPacks.All.SelectMany(p => p.Tags(language)).Select(TagTree.Leaf).ToList();
        var twice = leaves.GroupBy(l => l, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key);
        Assert.Empty(twice);
    }

    [Fact]
    public void Packs_are_tag_trees_in_both_languages()
    {
        foreach (var pack in TagPacks.All)
        {
            Assert.NotEmpty(pack.Tags("en"));
            Assert.Equal(pack.Tags("en").Count, pack.Tags("de").Count);
            Assert.All(pack.Tags("en").Concat(pack.Tags("de")), t => Assert.True(TagTree.IsPath(t), t));
            // Typed into the list, a pack tag stays as it is.
            Assert.Equal(pack.Tags("de"), AutoTags.ParseList(string.Join('\n', pack.Tags("de"))));
        }
        Assert.Equal(AutoTags.StarterList("en").Count, AutoTags.StarterList("de").Count);
    }

    [Fact]
    public void Adding_a_pack_turns_starter_words_into_its_trees()
    {
        var list = TagPacks.Add(["beach", "dog", "bird", "my cat Lilly"], Pack("animals"), "en");
        // "dog" and "bird" became the pack's tree tags in their place; the user's own tag stays.
        Assert.Equal("Animals/Dog", list[1]);
        Assert.Equal("Animals/Birds", list[2]);
        Assert.Contains("my cat Lilly", list);
        Assert.Contains("Animals/Elephant", list);
        Assert.DoesNotContain("dog", list);
        Assert.True(TagPacks.IsIn(list, Pack("animals"), "en"));
        Assert.False(TagPacks.IsIn(list, Pack("food"), "en"));
    }

    [Fact]
    public void A_word_already_in_another_tree_is_not_added_again()
    {
        var list = TagPacks.Add(["Zoo/Elephant"], Pack("animals"), "en");
        Assert.Contains("Zoo/Elephant", list);
        Assert.DoesNotContain("Animals/Elephant", list);
    }

    [Fact]
    public void Removing_a_pack_keeps_the_rest()
    {
        var list = TagPacks.Add(TagPacks.Add(["beach"], Pack("animals"), "en"), Pack("food"), "en");
        var less = TagPacks.Remove(list, Pack("animals"), "en");
        Assert.Contains("beach", less);
        Assert.Contains("Food/Pizza", less);
        Assert.DoesNotContain(less, t => t.StartsWith("Animals/"));
    }

    [Fact]
    public void Starter_list_with_packs_follows_the_tag_language()
    {
        var english = TagPacks.Add(AutoTags.StarterList("en"), Pack("landscape"), "en");
        var german = TagPacks.Translate(english, "en", "de");
        Assert.NotNull(german);
        Assert.Contains("Landschaft/Strand", german);
        Assert.Contains("Bildschirmfoto", german);
        Assert.Equal(english, TagPacks.Translate(german, "de", "en"));
        // A tag of the user's own can't be translated, so the list is kept as it is.
        Assert.Null(TagPacks.Translate([.. english, "Lilly"], "en", "de"));
    }
}
