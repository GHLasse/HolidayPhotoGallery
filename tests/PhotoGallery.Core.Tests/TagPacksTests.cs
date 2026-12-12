using PhotoGallery.Core.Library;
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

    [Fact]
    public void A_pizza_photo_gets_no_animal()
    {
        // The animals share little of the whole list, so the best of them isn't written.
        string[] labels = ["Food/Pizza", "Animals/Dog", "Animals/Cat", "Animals/Lion"];
        Assert.Equal(["Food/Pizza"], AutoTags.Pick(labels, [0.88, 0.05, 0.04, 0.03], 0.15));
    }

    [Fact]
    public void Similar_tags_in_one_tree_no_longer_split_the_vote()
    {
        // Each landscape word has under 15 % of the whole list, but together they clearly fit; inside the tree
        // beach and sea stand out, the starry sky doesn't.
        string[] labels = ["Landscape/Beach", "Landscape/Sea", "Landscape/Coast", "Landscape/Starry sky", "dog", "car"];
        double[] scores = [0.12, 0.11, 0.05, 0.01, 0.40, 0.31];
        Assert.Equal(["dog", "car", "Landscape/Beach", "Landscape/Sea", "Landscape/Coast"], AutoTags.Pick(labels, scores, 0.15));
        // Plain labels count as before.
        Assert.Equal(["dog", "car"], AutoTags.Pick(["dog", "car", "beach"], [0.5, 0.4, 0.1], 0.15));
    }

    [Fact]
    public void Deeper_branches_are_judged_in_turn()
    {
        string[] labels = ["Animals/Dog", "Animals/Birds", "Animals/Birds/Eagle", "Animals/Birds/Owl", "Food/Cake"];
        // A bird photo: the birds win inside Animals, the eagle inside Birds, and the branch label "Birds" is written too.
        var picked = AutoTags.Pick(labels, [0.02, 0.10, 0.70, 0.08, 0.10], 0.15);
        Assert.Equal(["Animals/Birds/Eagle", "Animals/Birds"], picked);
        // Nothing fits: nothing is written.
        Assert.Empty(AutoTags.Pick(labels, [0, 0, 0, 0, 0], 0.15));
    }

    [Fact]
    public void Slider_has_the_standard_in_the_middle()
    {
        Assert.Equal(AutoTagSettings.DefaultThreshold, AutoTagSettings.ThresholdFromSlider(50), 6);
        Assert.Equal(0.30, AutoTagSettings.ThresholdFromSlider(75), 6);
        Assert.Equal(0.075, AutoTagSettings.ThresholdFromSlider(25), 6);
        Assert.True(AutoTagSettings.ThresholdFromSlider(0) < 0.05);
        Assert.True(AutoTagSettings.ThresholdFromSlider(100) > 0.5);
        Assert.Equal(50, AutoTagSettings.SliderFromThreshold(0.15), 6);
        Assert.Equal(75, AutoTagSettings.SliderFromThreshold(0.30), 6);
    }
}
