using System.Globalization;
using System.Text.RegularExpressions;
using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Tests;

public sealed partial class ProgressLabelTests
{
    private static string WithCulture(string name, Func<string> text)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
        try
        {
            return text();
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Shows_the_label_then_how_far_of_the_total()
    {
        Assert.Equal("Looking for faces: 33,421 of 35,465",
                     WithCulture("en-GB", () => ProgressLabel.Of("Looking for faces", 33421, 35465)));
    }

    [Fact]
    public void Numbers_follow_the_region()
    {
        Assert.Equal("Looking for faces: 33.421 of 35.465",
                     WithCulture("de-DE", () => ProgressLabel.Of("Looking for faces", 33421, 35465)));
    }

    [Fact]
    public void The_count_never_breaks_across_lines()
    {
        var text = WithCulture("en-US", () => ProgressLabel.Of("Fingerprinting photos to find duplicates", 34031, 36125));

        Assert.DoesNotContain(' ', text[(text.IndexOf(':') + 1)..].TrimStart());
    }

    [Theory]
    [InlineData(-3, 10, "0 of 10")]
    [InlineData(12, 10, "10 of 10")]
    [InlineData(1, -1, "0 of 0")]
    public void Keeps_the_count_within_the_total(int current, int total, string expected)
    {
        Assert.Equal($"Saving: {expected}", WithCulture("en-US", () => ProgressLabel.Of("Saving", current, total)));
    }

    [Fact]
    public void A_queue_counts_what_is_done_plus_what_is_left_and_shows_the_one_worked_on()
    {
        // 2,109 waiting at the start: the first photo reads "1 of 2,109", and the total stays while the queue shrinks.
        var first = JobProgress.FromLeft(0, 2109);
        var later = JobProgress.FromLeft(100, 2009);

        Assert.Equal((1, 2109), (first.Next, first.Total));
        Assert.Equal((101, 2109), (later.Next, later.Total));
        Assert.Equal("Auto-tagging photos: 101 of 2,109", WithCulture("en-US", () => ProgressLabel.Of("Auto-tagging photos", later)));
    }

    [Fact]
    public void New_work_joining_a_queue_raises_the_total()
    {
        Assert.Equal(2159, JobProgress.FromLeft(100, 2059).Total);
    }

    [Fact]
    public void A_finished_queue_does_not_count_past_its_total()
    {
        Assert.Equal(0, JobProgress.FromLeft(0, 0).Next);
        Assert.Equal(5, JobProgress.FromLeft(5, 0).Next);
    }

    [Theory]
    [InlineData("Checking files for damage")]
    [InlineData("Checking files for damage…")]
    [InlineData("Checking files for damage...")]
    public void An_unknown_total_ends_in_one_ellipsis(string label)
    {
        Assert.Equal("Checking files for damage…", ProgressLabel.Unknown(label));
    }

    // ---- Every progress text in the app goes through ProgressLabel ----

    private static string AppFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var folder = Path.Combine(dir.FullName, "src", "PhotoGallery.App");
            if (Directory.Exists(folder))
                return folder;
        }
        throw new DirectoryNotFoundException("src/PhotoGallery.App");
    }

    // "Saving {0} of {1}…" or "Auto-tagging photos: {0:N0} to go": counts written by hand instead of with ProgressLabel.
    [GeneratedRegex(@"Tr\(\s*""[^""]*(\{\d(?::N0)?\} of \{\d(?::N0)?\}[^""]*…|\{\d(?::N0)?\} to go)[^""]*""")]
    private static partial Regex HandMadeProgress();

    [Fact]
    public void The_app_writes_no_progress_count_by_hand()
    {
        var found = Directory.EnumerateFiles(AppFolder(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => HandMadeProgress().Matches(File.ReadAllText(f)).Select(m => $"{Path.GetFileName(f)}: {m.Value}"))
            .ToList();

        Assert.Empty(found);
    }
}
