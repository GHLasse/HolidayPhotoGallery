using PhotoGallery.Core.Metadata;

namespace PhotoGallery.Core.Tests;

public sealed class FilterListSearchTests
{
    private static readonly string[] Tags =
    [
        "Animals", "Animals/Birds", "Animals/Birds/Seagull", "Animals/Elephant", "Animals/Gazelle",
        "Beach", "Café", "Elections", "Travel/Kenya",
    ];

    [Theory]
    [InlineData(0, false)]
    [InlineData(20, false)]
    [InlineData(21, true)]
    [InlineData(500, true)]
    public void SearchBoxOnlyForListsOverTwenty(int count, bool shows) =>
        Assert.Equal(shows, FilterListSearch.ShowsSearch(count));

    [Fact]
    public void EmptyQueryKeepsTheWholeList()
    {
        Assert.Equal(Tags, FilterListSearch.Filter(Tags, t => t, ""));
        Assert.Equal(Tags, FilterListSearch.Filter(Tags, t => t, "   "));
        Assert.Equal(Tags, FilterListSearch.Filter(Tags, t => t, null));
    }

    [Fact]
    public void FindsSubTagsByTheirOwnName() =>
        Assert.Equal(["Animals/Birds/Seagull"], FilterListSearch.Filter(Tags, t => t, "seag"));

    [Fact]
    public void ParentFindsEverythingUnderIt() =>
        Assert.Equal(["Animals", "Animals/Birds", "Animals/Birds/Seagull", "Animals/Elephant", "Animals/Gazelle"],
                     FilterListSearch.Filter(Tags, t => t, "animals"));

    [Fact]
    public void WordStartsComeFirstThenListOrder()
    {
        // Elephant and Elections start with "el", Gazelle and Travel only have it inside.
        Assert.Equal(["Animals/Elephant", "Elections", "Animals/Gazelle", "Travel/Kenya"], FilterListSearch.Filter(Tags, t => t, "el"));
        // "ll": only inside words, so plain list order.
        Assert.Equal(["Animals/Birds/Seagull", "Animals/Gazelle"], FilterListSearch.Filter(Tags, t => t, "ll"));
    }

    [Theory]
    [InlineData("animals elephant")]
    [InlineData("elephant animals")]
    [InlineData("Animals/Ele")]
    [InlineData("animals › ele")]
    [InlineData("animals > ele")]
    public void SeveralWordsMustAllMatch(string query) =>
        Assert.Equal(["Animals/Elephant"], FilterListSearch.Filter(Tags, t => t, query));

    [Theory]
    [InlineData("cafe")]
    [InlineData("CAFÉ")]
    public void IgnoresCaseAndAccents(string query) =>
        Assert.Equal(["Café"], FilterListSearch.Filter(Tags, t => t, query));

    [Fact]
    public void NoMatchGivesAnEmptyList() =>
        Assert.Empty(FilterListSearch.Filter(Tags, t => t, "zebra"));

    [Fact]
    public void WorksForNames()
    {
        string[] people = ["Anna Schmidt", "Jörg Meier", "Maria", "Tom Anders"];
        Assert.Equal(["Anna Schmidt", "Tom Anders"], FilterListSearch.Filter(people, p => p, "an"));
        Assert.Equal(["Jörg Meier"], FilterListSearch.Filter(people, p => p, "jorg"));
    }
}
