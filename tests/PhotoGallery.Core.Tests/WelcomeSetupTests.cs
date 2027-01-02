using PhotoGallery.Core.Library;
using PhotoGallery.Core.Setup;

namespace PhotoGallery.Core.Tests;

public class WelcomeSetupTests
{
    [Fact]
    public void Settings_from_before_keep_everything_on()
    {
        var settings = new LibrarySettings();

        Assert.True(settings.AiAllowed());
        Assert.True(settings.TaggingAllowed());
        Assert.True(settings.Uses(OnlineServices.GooglePhotos));
        Assert.True(settings.Uses(OnlineServices.OneDrive));
    }

    [Theory]
    [InlineData(AiLevel.Light, true, true, false, "off")]
    [InlineData(AiLevel.Off, false, false, false, "off")]
    public void A_lower_level_switches_background_jobs_off(AiLevel level, bool allowed, bool people, bool tagging, string automatic)
    {
        var settings = new LibrarySettings();

        settings.SetAiLevel(level);

        Assert.Equal(allowed, settings.AiAllowed());
        Assert.Equal(people, settings.FindPeopleAutomatically);
        Assert.Equal(tagging, settings.TaggingAllowed());
        Assert.Equal(tagging, settings.AutoTagging.SearchByMeaning);
        Assert.Equal(automatic, settings.AutoTagging.Automatic);
    }

    [Fact]
    public void Back_to_everything_switches_them_on_again()
    {
        var settings = new LibrarySettings();
        settings.SetAiLevel(AiLevel.Off);

        settings.SetAiLevel(AiLevel.Everything);

        Assert.True(settings.FindPeopleAutomatically);
        Assert.True(settings.AutoTagging.SearchByMeaning);
        Assert.Equal(AutoTagSettings.AutomaticNew, settings.AutoTagging.Automatic);
    }

    [Fact]
    public void The_same_level_again_keeps_switches_set_by_hand()
    {
        var settings = new LibrarySettings { FindPeopleAutomatically = false };

        settings.SetAiLevel(AiLevel.Everything);

        Assert.False(settings.FindPeopleAutomatically);
    }

    [Fact]
    public void Skipped_questions_change_nothing()
    {
        var settings = new LibrarySettings { Theme = "dark", SlideshowOwnMusic = 2 };

        new WelcomeAnswers().ApplyTo(settings);

        Assert.Equal("dark", settings.Theme);
        Assert.Equal(2, settings.SlideshowOwnMusic);
        Assert.Equal(1, settings.SlideshowSpecialGap);
        Assert.Null(settings.AiLevel);
        Assert.Null(settings.Services);
    }

    [Theory]
    [InlineData(MusicChoice.BuiltIn, true, 0, 0)]
    [InlineData(MusicChoice.BuiltInAndOwn, true, 1, 1)]
    [InlineData(MusicChoice.None, false, 1, 0)]
    public void The_music_answer_sets_the_slideshow_music(MusicChoice choice, bool music, int own, int folders)
    {
        var settings = new LibrarySettings();

        new WelcomeAnswers { Music = choice, MusicFolder = "Music" }.ApplyTo(settings);

        Assert.Equal(music, settings.SlideshowMusic);
        Assert.Equal(own, settings.SlideshowOwnMusic);
        Assert.Equal(folders, settings.MusicFolders.Count);
    }

    [Fact]
    public void Answers_are_saved_and_read_back()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var settings = new LibrarySettings();
        new WelcomeAnswers
        {
            Style = LookStyle.Fancy,
            Services = [OnlineServices.OneDrive],
            PlaceNames = true,
            Ai = AiLevel.Light,
        }.ApplyTo(settings);

        try
        {
            settings.Save(path);
            var read = LibrarySettings.Load(path);

            Assert.Equal(AiLevel.Light, read.Level());
            Assert.Contains("\"Light\"", File.ReadAllText(path));
            Assert.True(read.Uses(OnlineServices.OneDrive));
            Assert.False(read.Uses(OnlineServices.GooglePhotos));
            Assert.True(read.AddPlaceNamesAutomatically);
            Assert.Equal(2, read.SlideshowSpecialGap);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
