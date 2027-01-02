using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Setup;

/// <summary>Calm: quiet colours and few special slideshow moves. Fancy: lively colours and many.</summary>
public enum LookStyle
{
    Calm,
    Fancy,
}

/// <summary>The welcome guide's music question.</summary>
public enum MusicChoice
{
    BuiltIn,
    BuiltInAndOwn,
    None,
}

/// <summary>
/// What was answered in the welcome guide. A null answer is a skipped question and leaves that setting as it is.
/// The photo folder is not here: the app adds it to the library like any other folder.
/// </summary>
public sealed record WelcomeAnswers
{
    public string? Language { get; init; }

    /// <summary>"light", "dark" or "system".</summary>
    public string? Theme { get; init; }

    public string? Palette { get; init; }
    public LookStyle? Style { get; init; }

    /// <summary>Keys of <see cref="OnlineServices"/>; empty for "none of these".</summary>
    public IReadOnlyList<string>? Services { get; init; }

    public bool? PlaceNames { get; init; }
    public MusicChoice? Music { get; init; }

    /// <summary>The folder with the user's own music, for <see cref="MusicChoice.BuiltInAndOwn"/>.</summary>
    public string? MusicFolder { get; init; }

    public AiLevel? Ai { get; init; }

    public void ApplyTo(LibrarySettings settings)
    {
        settings.UiLanguage = Language ?? settings.UiLanguage;
        settings.Theme = Theme ?? settings.Theme;
        settings.Palette = Palette ?? settings.Palette;
        if (Style is { } style)
        {
            settings.SlideshowSpecialGap = style == LookStyle.Calm ? 0 : 2;
        }

        if (Services is { } services)
        {
            settings.Services = [.. services];
        }

        settings.AddPlaceNamesAutomatically = PlaceNames ?? settings.AddPlaceNamesAutomatically;

        if (Music is { } music)
        {
            settings.SlideshowMusic = music != MusicChoice.None;
            if (music == MusicChoice.BuiltIn)
            {
                settings.SlideshowOwnMusic = 0;
            }
            else if (music == MusicChoice.BuiltInAndOwn)
            {
                settings.SlideshowOwnMusic = 1;
                if (MusicFolder is { Length: > 0 } folder && !settings.MusicFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                {
                    settings.MusicFolders.Add(folder);
                }
            }
        }

        if (Ai is { } level)
        {
            settings.SetAiLevel(level);
        }
    }
}
