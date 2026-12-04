using PhotoGallery.Core.Import;

namespace PhotoGallery.Core.Tests;

public sealed class WebAddressTests
{
    [Theory]
    [InlineData("https://example.com/holiday/", "https://example.com/holiday/")]
    [InlineData("  http://example.com/a?b=1  ", "http://example.com/a?b=1")]
    [InlineData("www.example.com/gallery", "https://www.example.com/gallery")]
    [InlineData("HTTPS://Example.com/", "https://example.com/")]
    public void PastedAddressOpensTheDialog(string text, string expected) =>
        Assert.Equal(expected, WebAddress.FromPastedText(text)?.ToString());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("holiday photos")]
    [InlineData("see https://example.com/ for more")]
    [InlineData("example.com")]
    [InlineData("C:\\Photos\\Lisbon")]
    [InlineData("file:///C:/Photos/a.jpg")]
    [InlineData("ftp://example.com/a.jpg")]
    [InlineData("https://localhost/")]
    [InlineData("https://example.com/a\nhttps://example.com/b")]
    public void OtherTextIsNoAddress(string? text) => Assert.Null(WebAddress.FromPastedText(text));

    [Theory]
    [InlineData("example.com/holiday", true)]
    [InlineData("https://example.com", true)]
    [InlineData("ftp://example.com", false)]
    [InlineData("", false)]
    public void TypedAddress(string text, bool ok) => Assert.Equal(ok, WebAddress.TryParse(text, out _));

    [Fact]
    public void ChosenPhotosLoadFirstInGalleryOrder()
    {
        string[] tiles = ["a", "b", "c", "d", "e"];
        var chosen = new HashSet<string> { "d", "b" };
        var loaded = new HashSet<string>();
        var order = new List<string>();
        while (WebPreviewOrder.Next(tiles, chosen, loaded) is { } next)
        {
            loaded.Add(next);
            order.Add(next);
            if (next == "d")
                chosen.Add("e"); // ticked while the others load: next in line
        }
        Assert.Equal(["b", "d", "e", "a", "c"], order);
    }

    [Fact]
    public void NothingChosenLoadsInGalleryOrder()
    {
        string[] tiles = ["a", "b"];
        Assert.Equal("a", WebPreviewOrder.Next(tiles, new HashSet<string>(), new HashSet<string>()));
        Assert.Null(WebPreviewOrder.Next(tiles, new HashSet<string>(), new HashSet<string> { "a", "b" }));
    }
}
