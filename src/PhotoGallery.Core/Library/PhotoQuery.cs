namespace PhotoGallery.Core.Library;

/// <summary>What to show in the photo grid.</summary>
public sealed record PhotoQuery
{
    /// <summary>Only photos in this folder (and, with <see cref="IncludeSubfolders"/>, below it).</summary>
    public string? Folder { get; init; }

    public bool IncludeSubfolders { get; init; } = true;

    /// <summary>The order to show the photos in (a <see cref="PhotoSort"/> key).</summary>
    public string Sort { get; init; } = PhotoSort.Oldest;

    /// <summary>Free text matched against file name, caption, tags and place names. Every word must match.</summary>
    public string? Text { get; init; }

    /// <summary>Every one of these tags must be present.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Every one of these people must be named in the photo.</summary>
    public IReadOnlyList<string> People { get; init; } = [];

    public int MinRating { get; init; }

    /// <summary>Only photos without stars (rating 0, or a negative rating some apps write for rejected).</summary>
    public bool UnratedOnly { get; init; }

    public bool FlaggedOnly { get; init; }

    /// <summary>Only rejected photos, e.g. to check them before they go to the Recycle Bin.</summary>
    public bool RejectedOnly { get; init; }

    /// <summary>Only photos with none of the user's own tags (auto tags don't count, they still need checking).</summary>
    public bool WithoutTags { get; init; }

    /// <summary>Only photos with nobody named in them.</summary>
    public bool WithoutPeople { get; init; }

    /// <summary>
    /// Only photos with a face found on them that has no name yet, even when others on the photo are named.
    /// Hidden faces don't count, nor photos not looked at for faces yet. A person named on the photo without
    /// a face of their own (e.g. added to the whole photo) is taken to be one of its unnamed faces.
    /// </summary>
    public bool WithUnnamedFaces { get; init; }

    /// <summary>Only photos (not videos) the face finder has not looked at yet.</summary>
    public bool NotFaceScanned { get; init; }

    /// <summary>Only photos without a GPS position, to place on the map.</summary>
    public bool WithoutLocation { get; init; }

    /// <summary>Only photos without a date taken.</summary>
    public bool WithoutDate { get; init; }

    /// <summary>Only photos with no camera in their metadata (scans, screenshots, edited copies).</summary>
    public bool WithoutCamera { get; init; }

    /// <summary>Only photos from this country (as written in the file's place names).</summary>
    public string? Country { get; init; }

    /// <summary>Only photos from one of these countries: one country's names in the languages it was tagged in.</summary>
    public IReadOnlyList<string>? Countries { get; init; }

    /// <summary>Only photos from this city.</summary>
    public string? City { get; init; }

    /// <summary>Only photos without a country in their place names.</summary>
    public bool WithoutPlace { get; init; }

    /// <summary>Only photos from this camera (as in <see cref="IndexedPhoto.Camera"/>).</summary>
    public string? Camera { get; init; }

    /// <summary>Inclusive, compared with the local time the photo was taken.</summary>
    public DateTime? TakenFrom { get; init; }

    /// <summary>Inclusive: a date with no time covers that whole day.</summary>
    public DateTime? TakenTo { get; init; }

    /// <summary>Photos, videos or both.</summary>
    public MediaKind Media { get; init; }

    /// <summary>Only photos whose file the health check found damaged (<see cref="FileCheck"/>), or whose thumbnail is broken (<see cref="PreviewCheck"/>).</summary>
    public bool DamagedOnly { get; init; }

    /// <summary>Only photos whose name claims the wrong format (<see cref="FileHealth.Misnamed"/>).</summary>
    public bool MisnamedOnly { get; init; }

    /// <summary>Only photos with a quality hint to show (C-4): possibly blurry, too dark or too bright.</summary>
    public bool QualityHintsOnly { get; init; }

    /// <summary>Only the photo with this path.</summary>
    public string? ExactPath { get; init; }
}

/// <summary>Which kind of files the grid shows.</summary>
public enum MediaKind
{
    All,
    Photos,
    Videos,
}
