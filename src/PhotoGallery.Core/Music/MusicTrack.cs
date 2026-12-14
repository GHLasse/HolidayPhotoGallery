namespace PhotoGallery.Core.Music;

/// <summary>Where a song comes from.</summary>
public static class MusicSources
{
    /// <summary>Shipped with the app (generated with Lyria, or public domain).</summary>
    public const string Lyria = "lyria", PublicDomain = "public-domain";

    /// <summary>A song from the user's own music folder (the folder scan plugs in here).</summary>
    public const string Folder = "folder";
}

/// <summary>Special uses of a song; a song without a role is a plain "scenery" or regional one.</summary>
public static class MusicRoles
{
    public const string Wedding = "wedding", Kids = "kids", Winter = "winter", Action = "action", Party = "party",
                        City = "city", Remembering = "remembering", Fallback = "fallback", OldPhotos = "old-photos",
                        Finale = "finale";

    /// <summary>Roles a song gets chosen for by the photos' tags alone, before any place is looked at.</summary>
    public static readonly IReadOnlySet<string> Occasions = new HashSet<string>
    {
        Wedding, Kids, Winter, Action, Remembering,
    };
}

/// <summary>One song the slideshow can play.</summary>
/// <param name="Id">A stable name, e.g. "lyria-01".</param>
/// <param name="File">The file, relative to the folder the song list sits in (null: not delivered yet).</param>
/// <param name="Countries">Two-letter ISO codes of the countries whose trips it suits.</param>
/// <param name="Tags">Photo tags (English and German) that point to it.</param>
/// <param name="Pending">Its licence is not confirmed yet: it is listed in the credits but never played.</param>
public sealed record MusicTrack(string Id, string Source, string? File, string Theme, string Title, string Composer,
                                string Licence, double DurationSec, IReadOnlyList<string> Mood,
                                IReadOnlyList<string> Countries, IReadOnlyList<string> Tags, string? Role,
                                bool Pending = false)
{
    public bool IsBuiltIn => Source != MusicSources.Folder;
}

/// <summary>Where the slideshow gets its songs: the built-in ones, and later the user's own music folder.</summary>
public interface IMusicSource
{
    IReadOnlyList<MusicTrack> Tracks { get; }

    /// <summary>The full path of a song's file, or null when the file isn't there.</summary>
    string? PathOf(MusicTrack track);
}
