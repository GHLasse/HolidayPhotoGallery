namespace PhotoGallery.Core.Music;

/// <summary>Why a music file isn't offered for slideshows. Anything but <see cref="None"/> keeps it out of the choice.</summary>
public enum MusicSkip
{
    /// <summary>A song that can be played.</summary>
    None = 0,
    /// <summary>Shorter than a minute: a jingle, a ringtone or a sound effect.</summary>
    TooShort = 1,
    /// <summary>Longer than twelve minutes: a podcast, an audiobook or a DJ mix.</summary>
    TooLong = 2,
    /// <summary>Its genre says speech: podcast, audiobook, spoken word, comedy and the like.</summary>
    SpeechGenre = 3,
    /// <summary>It lies in a folder named like a podcast or audiobook folder.</summary>
    SpeechFolder = 4,
    /// <summary>Rated one star: the owner doesn't want it.</summary>
    OneStar = 5,
    /// <summary>Copy protected (e.g. an old iTunes .m4p): the app can't play it.</summary>
    Protected = 6,
    /// <summary>Its details couldn't be read (damaged, locked, not really audio).</summary>
    Unreadable = 7,
}

/// <summary>
/// One music file as the music index knows it, from its tags. Files stay the source of truth: this is only a
/// cache, read again when the file's size or date changes.
/// </summary>
public sealed record MusicTrack(
    string Path,
    string Root,
    long FileSize,
    long FileModifiedTicks,
    string Title,
    string Artist,
    string Album,
    string Genre,
    int? Year,
    int Seconds,
    int Rating,
    int? Bpm,
    MusicSkip Skip)
{
    /// <summary>Whether slideshows may use it.</summary>
    public bool IsUsable => Skip == MusicSkip.None;
}

/// <summary>
/// Where slideshow music comes from: the tracks built into the app, or the songs in the user's own music
/// folders. Both give the same kind of track, so the player and the choice by mood don't care which it is.
/// </summary>
public interface IMusicSource
{
    /// <summary>A short name for lists, e.g. "Built-in" or "Your music".</summary>
    string Name { get; }

    /// <summary>The tracks that can be played now.</summary>
    IReadOnlyList<MusicTrack> GetTracks();
}
