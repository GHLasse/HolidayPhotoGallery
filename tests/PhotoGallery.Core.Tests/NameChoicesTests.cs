using PhotoGallery.Core.Faces;

namespace PhotoGallery.Core.Tests;

public sealed class NameChoicesTests
{
    private static readonly string[] Likely = ["Anna Berg", "Tom Berg", "Lena"];
    private static readonly string[] Everyone = ["Tom Berg", "Anna Berg", "Lena", "René Martin", "Marta", "Johanna", "Ben"];

    [Fact]
    public void NothingTypedShowsTheLikelyNames() =>
        Assert.Equal(Likely, NameChoices.Match("", Likely, Everyone));

    [Fact]
    public void MatchingSuggestionsComeFirst() =>
        Assert.Equal(["Anna Berg", "Johanna"], NameChoices.Match("anna", Likely, Everyone));

    [Fact]
    // Everyone comes in the library's order (most photos first).
    public void NoSuggestionFitsSoEveryoneIsSearched() =>
        Assert.Equal(["René Martin", "Marta"], NameChoices.Match("mart", Likely, Everyone));

    [Fact]
    public void IgnoresCaseAndAccents() =>
        Assert.Equal(["René Martin"], NameChoices.Match("RENE", Likely, Everyone));

    [Fact]
    public void FindsByLastNameAndNamesNoOneTwice() =>
        Assert.Equal(["Anna Berg", "Tom Berg"], NameChoices.Match("berg", Likely, Everyone));

    [Fact]
    public void ShowsAtMostTheMaximum() =>
        Assert.Equal(2, NameChoices.Match("e", Likely, Everyone, max: 2).Count);

    [Fact]
    public void UnknownNameFindsNothing() =>
        Assert.Empty(NameChoices.Match("zoe", Likely, Everyone));
}
