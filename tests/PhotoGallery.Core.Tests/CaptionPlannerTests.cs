using System.Globalization;
using PhotoGallery.Core.Slideshow;

namespace PhotoGallery.Core.Tests;

public class CaptionPlannerTests
{
    private static readonly SlidePlace Antalya = new(36.9, 30.7, "Antalya", "Turkey"), Rome = new(41.9, 12.5, "Rome", "Italy"),
        Trastevere = new(41.89, 12.48, "Trastevere", "Italy");

    private static Slide At(SlidePlace? place, int month = 7) => new($"{place?.Name}{month}.jpg", false, new DateTime(2019, month, 3), place);

    private static CaptionPlanner Planner() => new(CultureInfo.GetCultureInfo("en-US"));

    private static readonly ISlideTransition Cut = SlideTransitions.Cut;

    [Fact]
    public void ANewPlaceGetsACaptionOnce()
    {
        var planner = Planner();
        Assert.Equal(new StoryCaption("Antalya, Turkey", "July 2019"), planner.Next(At(Antalya), Cut));
        Assert.Null(planner.Next(At(Antalya, 8), Cut));
        Assert.Null(planner.Next(At(null), Cut));
        Assert.Null(planner.Next(At(Antalya), Cut)); // a photo without a place in between changes nothing
        Assert.Equal("Rome, Italy", planner.Next(At(Rome), new LightTableTransition())!.Title);
        Assert.Null(planner.Next(At(Trastevere), Cut)); // next door
    }

    [Fact]
    public void MovesThatNameThePlaceTakeTheCaptionsPlace()
    {
        var planner = Planner();
        planner.Next(At(Antalya), Cut);
        Assert.Null(planner.Next(At(Rome), new TravelTransition(Antalya, Rome)));
        Assert.Null(planner.Next(At(Rome), Cut)); // the map has told it
        Assert.NotNull(planner.Next(At(Antalya), new PageTurnTransition()));
        Assert.Null(Planner().Next(At(Rome), Cut, introduced: true));
    }

    [Fact]
    public void TheWashingLineWritesThePlaceWhenItChanges()
    {
        var change = new WashingLineTransition([At(Antalya), At(Rome)], 0, 1);
        Assert.Equal("Rome", change.PlaceOf(1));
        var planner = Planner();
        planner.Next(At(Antalya), Cut);
        Assert.Null(planner.Next(At(Rome), change));
        Assert.Null(new WashingLineTransition([At(Rome), At(Rome, 8)], 0, 1).PlaceOf(1));
        Assert.Null(new WashingLineTransition([At(Rome), At(null)], 0, 1).PlaceOf(0));
    }

    [Fact]
    public void AStoryIsIntroducedOnceUnlessItsMoveDidIt()
    {
        var about = new StoryAbout("Anna", new DateTime(2015, 2, 1), new DateTime(2024, 5, 1));
        var first = At(Rome) with { Story = 2, Opens = "photo-pile", About = about };
        Assert.Equal(new StoryCaption("Anna", "2015 – 2024"), Planner().Next(first, Cut));
        Assert.Null(Planner().Next(At(Antalya) with { Story = 2 }, Cut)); // inside a story the place may change freely
        Assert.Null(Planner().Next(first, new TravelTransition(Antalya, Rome)));
        var face = new SlideFace("Anna", new Core.Faces.FaceBox(0.3, 0.3, 0.2, 0.2));
        Assert.Null(Planner().Next(first, new FaceToFaceTransition(At(Antalya), face with { Name = "Ben" }, first, face, [], [])));
        Assert.Equal(new StoryCaption("2015 – 2024", null), Planner().Next(first with { About = about with { Title = null } }, Cut));
    }

    [Fact]
    public void TextsNameOnlyWhatIsKnown()
    {
        Assert.Equal("Turkey", CaptionPlanner.PlaceText(new SlidePlace(1, 1, "Turkey", "Turkey")));
        Assert.Null(CaptionPlanner.PlaceText(new SlidePlace(1, 1)));
        Assert.Equal("2019", Planner().MonthText(new DateTime(2019, 2, 1), new DateTime(2019, 5, 1)));
        Assert.Null(Planner().MonthText(null, null));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(20)]
    public void ACaptionIsGoneBeforeThePhotoOrAfterFiveSeconds(double hold)
    {
        Assert.Equal(0, CaptionTiming.Alpha(0, hold));
        Assert.Equal(1, CaptionTiming.Alpha(1, hold), 6);
        Assert.Equal(0, CaptionTiming.Alpha(Math.Min(hold - 0.1, 5), hold), 6);
        Assert.Equal([0, 1, 2, 3, 4], new[] { 0, 0.1, 1, CaptionTiming.OutAt(hold) + 0.1, 5.5 }.Select(t => CaptionTiming.Phase(t, hold)));
    }
}
