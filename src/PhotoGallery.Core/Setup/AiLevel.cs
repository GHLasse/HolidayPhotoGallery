using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Setup;

/// <summary>How much AI runs on this PC. One stored choice, asked by the welcome guide and changed in Settings.</summary>
public enum AiLevel
{
    /// <summary>People, tags, search by meaning and the editing tools.</summary>
    Everything,

    /// <summary>For a PC that is not powerful: people only in the background; editing tools still ask on first use.</summary>
    Light,

    /// <summary>Nothing runs, nothing is downloaded, and AI buttons are hidden.</summary>
    Off,
}

/// <summary>What the chosen <see cref="AiLevel"/> allows. A settings file from before the choice existed counts as everything.</summary>
public static class AiRules
{
    public static AiLevel Level(this LibrarySettings settings) => settings.AiLevel ?? AiLevel.Everything;

    /// <summary>AI buttons are shown, and their models may be downloaded when a tool is first used.</summary>
    public static bool AiAllowed(this LibrarySettings settings) => settings.Level() != AiLevel.Off;

    /// <summary>Auto-tagging and search by meaning (they need the large tagging model).</summary>
    public static bool TaggingAllowed(this LibrarySettings settings) => settings.Level() == AiLevel.Everything;

    /// <summary>
    /// Stores the choice and switches the background jobs to match. Choosing the level that is already in
    /// force changes no switch, so what was set by hand in Settings stays.
    /// </summary>
    public static void SetAiLevel(this LibrarySettings settings, AiLevel level)
    {
        var before = settings.Level();
        settings.AiLevel = level;
        if (level == before)
        {
            return;
        }

        if (level == AiLevel.Off)
        {
            settings.FindPeopleAutomatically = false;
        }
        else if (before == AiLevel.Off)
        {
            settings.FindPeopleAutomatically = true;
        }

        if (level == AiLevel.Everything)
        {
            settings.AutoTagging.Automatic = AutoTagSettings.AutomaticNew;
            settings.AutoTagging.SearchByMeaning = true;
        }
        else
        {
            settings.AutoTagging.Automatic = AutoTagSettings.AutomaticOff;
            settings.AutoTagging.SearchByMeaning = false;
        }
    }
}
