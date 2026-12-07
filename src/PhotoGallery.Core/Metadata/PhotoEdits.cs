using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Metadata;

/// <summary>
/// Trims and joins the info pane's edits before they are written (Lasse 2026-12-01): removing a tag from 2,500
/// selected photos should only write the 64 that have it, and several edits of the same photos one write each.
/// </summary>
public static class PhotoEdits
{
    /// <summary>
    /// The part of <paramref name="changes"/> that would change something on <paramref name="photo"/>: tags, auto
    /// tags, rating, flag, reject mark and caption the photo already has are left out, so the result is empty when
    /// nothing changes. Other fields (a date, a place...) are kept as they are.
    /// </summary>
    public static MetadataChanges WhatChanges(IndexedPhoto photo, MetadataChanges changes)
    {
        var tags = changes.Tags is { } t && SameTags(t, photo.Tags) ? null : changes.Tags;
        var autoTags = changes.AutoTags is { } a && SameTags(a, photo.AutoTags) ? null : changes.AutoTags;
        var rating = changes.Rating is { } r && r == Math.Max(photo.Rating, 0) ? null : changes.Rating;
        var caption = changes.Caption is { } c && c == (photo.Caption ?? "") ? null : changes.Caption;
        var flagged = changes.Flagged is { } f && f == photo.Flagged ? null : changes.Flagged;
        var rejected = changes.Rejected is { } x && x == photo.Rejected ? null : changes.Rejected;
        return changes with { Tags = tags, AutoTags = autoTags, Rating = rating, Caption = caption, Flagged = flagged, Rejected = rejected };
    }

    // The same tags in the same order and spelling; doubled or blank entries in the file don't count as a change.
    private static bool SameTags(IReadOnlyList<string> wanted, IReadOnlyList<string> has) =>
        TagList.Normalize(wanted).SequenceEqual(TagList.Normalize(has), StringComparer.Ordinal);

    /// <summary>
    /// Two edits of the same file as one write: each field the later edit sets replaces the earlier one (both were
    /// made against what the photo showed, so the later one already includes the earlier), the rest is kept.
    /// </summary>
    public static MetadataChanges Combine(MetadataChanges earlier, MetadataChanges later) => new()
    {
        Tags = later.Tags ?? earlier.Tags,
        AutoTags = later.AutoTags ?? earlier.AutoTags,
        Rating = later.Rating ?? earlier.Rating,
        // A flag and a reject mark are one field in the file (the pick label), so a flag after a reject that is
        // still waiting replaces it, and the other way round.
        Flagged = later.Flagged ?? (later.Rejected == true && earlier.Flagged == true ? null : earlier.Flagged),
        Rejected = later.Rejected ?? (later.Flagged == true && earlier.Rejected == true ? null : earlier.Rejected),
        Caption = later.Caption ?? earlier.Caption,
        DateTaken = later.DateTaken ?? earlier.DateTaken,
        ShiftCreateDateBy = earlier.ShiftCreateDateBy is { } first && later.ShiftCreateDateBy is { } second
            ? first + second : later.ShiftCreateDateBy ?? earlier.ShiftCreateDateBy,
        SyncOtherDates = later.DateTaken is not null ? later.SyncOtherDates : earlier.SyncOtherDates || later.SyncOtherDates,
        RaiseModifyDates = later.DateTaken is not null ? later.RaiseModifyDates : earlier.RaiseModifyDates || later.RaiseModifyDates,
        DatesBeforeSync = later.DatesBeforeSync ?? earlier.DatesBeforeSync,
        Orientation = later.Orientation ?? earlier.Orientation,
        VideoRotation = later.VideoRotation ?? earlier.VideoRotation,
        // A new position after "remove location" puts one back, and a removal after a new position removes it.
        Location = later.RemoveLocation ? null : later.Location ?? earlier.Location,
        RemoveLocation = later.RemoveLocation || (earlier.RemoveLocation && later.Location is null),
        Direction = later.Direction ?? earlier.Direction,
        Altitude = later.Altitude ?? earlier.Altitude,
        GpsTimeUtc = later.GpsTimeUtc ?? earlier.GpsTimeUtc,
        PersonNames = later.PersonNames ?? earlier.PersonNames,
        Place = later.Place ?? earlier.Place,
        Camera = later.Camera ?? earlier.Camera,
        Copyright = later.Copyright ?? earlier.Copyright,
        Creator = later.Creator ?? earlier.Creator,
        SourceUrl = later.SourceUrl ?? earlier.SourceUrl,
        People = later.People ?? earlier.People,
    };
}
