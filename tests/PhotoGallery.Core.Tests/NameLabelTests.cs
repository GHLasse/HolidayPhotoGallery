using PhotoGallery.Core.Faces;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public sealed class NameLabelTests
{
    private const double Screen = 16.0 / 9;

    // A 3:2 landscape photo on a 16:9 screen is fitted by width... 1.5 < 1.78, so by height: it fills the screen's height.
    private static SlideFace Face(string name, double x = 0.4, double y = 0.3, double height = 0.2) => new(name, new FaceBox(x, y, height * 0.5, height));

    private static Slide Photo(int i, params SlideFace[] faces) => new($"{i}.jpg", false, Faces: faces, Aspect: 1.5);

    [Fact]
    public void APersonsStoryRingsTheirFaceUnlessItsMoveSaysWho()
    {
        var slide = Photo(0, Face("Ben", x: 0.1), Face("Anna", height: 0.6, y: 0.2)) with { Story = 2, About = new StoryAbout("Anna", null, null, Person: true) };

        Assert.Equal("Anna", NameIntros.StoryFace(slide, SlideTransitions.Cut, 1.5)?.Name);
        Assert.Null(NameIntros.StoryFace(slide with { About = new StoryAbout("Lisbon", null, null) }, SlideTransitions.Cut, 1.5));
        Assert.Null(NameIntros.StoryFace(slide with { Faces = [Face("Anna", height: 0.02)] }, SlideTransitions.Cut, 1.5));
        Assert.Null(NameIntros.StoryFace(slide, new FaceToFaceTransition(slide, Face("Anna"), slide, Face("Ben"), [], []), 1.5));
    }

    private static List<Slide> Show(int count, Func<int, SlideFace[]> faces) => Enumerable.Range(0, count).Select(i => Photo(i, faces(i))).ToList();

    [Fact]
    public void A_person_is_named_once_on_the_earliest_good_photo()
    {
        var slides = Show(10, i => [Face("Mia")]);
        var plan = NameIntros.Plan(slides, Screen, 5);
        Assert.Equal([0], plan.Keys);
        Assert.Equal("Mia", plan[0].Single().Name);
    }

    [Fact]
    public void Names_are_case_insensitive_and_taken_ones_stay_out()
    {
        var slides = Show(6, i => [Face("mia")]);
        Assert.Empty(NameIntros.Plan(slides, Screen, 5, named: ["Mia"]));
    }

    [Fact]
    public void A_named_photo_is_followed_by_two_photos_without_names()
    {
        var slides = Show(12, i => [Face($"P{i}")]);
        var keys = NameIntros.Plan(slides, Screen, 5).Keys.OrderBy(k => k).ToList();
        Assert.Equal([0, 3, 6, 9], keys);
    }

    [Fact]
    public void Rare_people_are_named_before_common_ones()
    {
        // Ann is on every photo, Bo only on photo 1: Bo gets photo 1, Ann can't use photos 0 or 2 (too close) so she gets 4.
        var slides = Show(8, i => i == 1 ? [Face("Ann"), Face("Bo", 0.6)] : [Face("Ann")]);
        var plan = NameIntros.Plan(slides, Screen, 5);
        Assert.Equal(["Ann", "Bo"], plan[1].Select(f => f.Name).Order());
        Assert.False(plan.ContainsKey(0));
    }

    [Fact]
    public void At_most_three_names_on_a_photo_and_the_rest_wait_for_another_photo()
    {
        var four = new[] { Face("A", 0.05), Face("B", 0.25), Face("C", 0.5), Face("D", 0.75) };
        var slides = Show(8, i => i == 0 ? four : []);
        slides[5] = Photo(5, four[3]);
        var plan = NameIntros.Plan(slides, Screen, 5);
        Assert.Equal(3, plan[0].Count);
        Assert.Equal("D", plan[5].Single().Name);
    }

    [Fact]
    public void A_photo_with_more_than_six_named_faces_has_no_names()
    {
        var faces = Enumerable.Range(0, 7).Select(i => Face($"P{i}", 0.02 + i * 0.13, 0.4, 0.1)).ToArray();
        Assert.Empty(NameIntros.Plan([Photo(0, faces)], Screen, 5));
    }

    [Fact]
    public void Videos_and_short_holds_get_no_names()
    {
        var video = new Slide("v.mp4", true, Faces: [Face("Mia")], Aspect: 1.5);
        Assert.Empty(NameIntros.Plan([video], Screen, 5));
        Assert.Empty(NameIntros.Plan([Photo(0, Face("Mia"))], Screen, 3.4));
        Assert.Single(NameIntros.Plan([Photo(0, Face("Mia"))], Screen, 3.5));
    }

    [Fact]
    public void Tiny_huge_and_off_screen_faces_are_not_good()
    {
        Assert.False(NameIntros.IsGoodFace(Face("a", height: 0.05), 1.5, Screen));
        Assert.False(NameIntros.IsGoodFace(Face("a", 0.2, 0.1, 0.6), 1.5, Screen));
        Assert.False(NameIntros.IsGoodFace(Face("a", 0.4, 0.0, 0.12), 1.5, Screen)); // ring leaves the top of the screen
        Assert.True(NameIntros.IsGoodFace(Face("a"), 1.5, Screen));
    }

    [Fact]
    public void A_person_twice_on_a_photo_is_named_on_the_bigger_face()
    {
        var plan = NameIntros.Plan([Photo(0, Face("Mia", 0.1, 0.3, 0.15), Face("Mia", 0.6, 0.3, 0.25))], Screen, 5);
        Assert.Equal(0.25, plan[0].Single().Box.Height);
    }

    [Fact]
    public void A_show_started_in_the_middle_names_only_the_photos_still_to_come()
    {
        var plan = NameIntros.Plan(Show(8, i => [Face("Mia")]), Screen, 5, firstIndex: 4);
        Assert.Equal([4], plan.Keys);
    }

    [Fact]
    public void Layout_puts_the_name_right_of_the_ring_and_left_when_there_is_no_room()
    {
        var middle = NameLabelLayout.Layout([Face("Mia", 0.3)], 1.5, Screen, 5);
        Assert.Equal(NameSide.Right, middle.Single().Side);
        var edge = NameLabelLayout.Layout([Face("Maximiliane Mustermann", 0.7)], 1.5, Screen, 5);
        Assert.Equal(NameSide.Left, edge.Single().Side);
    }

    [Fact]
    public void Layout_keeps_names_off_other_rings_and_apart()
    {
        var labels = NameLabelLayout.Layout([Face("Mia", 0.3), Face("Tom", 0.5)], 1.5, Screen, 8);
        Assert.Equal(2, labels.Count);
        Assert.All(labels, l => Assert.InRange(l.AnchorX, 0, Screen));
        Assert.True(labels[1].Start > labels[0].Start);
    }

    [Fact]
    public void Names_start_one_beat_after_each_other_and_not_when_there_is_no_time()
    {
        var two = NameLabelLayout.Layout([Face("Mia", 0.1), Face("Tom", 0.6)], 1.5, Screen, 8, beatGap: 0.5);
        Assert.Equal(0.5, two[1].Start - two[0].Start, 6);
        Assert.Empty(NameLabelLayout.Layout([Face("Mia")], 1.5, Screen, 1.5));
    }

    [Fact]
    public void The_drawing_grows_clockwise_then_fades_out_before_the_photo_changes()
    {
        var label = NameLabelLayout.Layout([Face("Mia")], 1.5, Screen, 6).Single();
        Assert.False(NameLabelLayout.At(label, label.Start - 0.01, 6).IsVisible);
        var mid = NameLabelLayout.At(label, label.Start + 0.3, 6);
        Assert.InRange(mid.RingProgress, 0.1, 0.99);
        Assert.Equal(0, mid.NameAlpha);
        var done = NameLabelLayout.At(label, label.Start + 1.5, 6);
        Assert.Equal(1, done.RingProgress);
        Assert.Equal(1, done.NameAlpha, 6);
        Assert.Equal(0, done.NameSlide, 6);
        Assert.False(NameLabelLayout.At(label, 6 - 0.2, 6).IsVisible);
    }

    [Fact]
    public void Without_animations_it_only_fades_in_and_out()
    {
        var label = NameLabelLayout.Layout([Face("Mia")], 1.5, Screen, 6).Single();
        var s = NameLabelLayout.At(label, label.Start + 0.15, 6, animations: false);
        Assert.Equal(1, s.RingProgress);
        Assert.InRange(s.NameAlpha, 0.4, 0.6);
        Assert.Equal(0, s.NameSlide);
    }

    [Fact]
    public void The_first_beat_at_or_after_a_time_is_found()
    {
        Assert.Equal(2.5, NameLabelLayout.NextBeat([1, 1.5, 2, 2.5, 3], 2.2));
        Assert.Null(NameLabelLayout.NextBeat([1, 2], 3));
    }
}
