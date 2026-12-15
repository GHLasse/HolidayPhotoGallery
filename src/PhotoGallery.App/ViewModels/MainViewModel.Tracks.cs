using PhotoGallery.Core.Library;
using PhotoGallery.Core.Metadata;
using PhotoGallery.Core.Tracks;

namespace PhotoGallery.App.ViewModels;

/// <summary>GPS tracks (G-4): the track library, how photos are matched to it, and the line on the map.</summary>
public sealed partial class MainViewModel
{
    /// <summary>The map shows the track (or the route between photos) this long before and after the current photo.</summary>
    public static readonly TimeSpan TrackLineSpan = TimeSpan.FromHours(4);

    public TrackLibrary TrackFiles { get; } = new(TrackLibrary.DefaultFolder(DataFolder));

    public Task<IReadOnlyList<GpsTrack>> TracksAsync() => Task.Run(TrackFiles.Tracks);

    /// <summary>The time zone photos without a saved offset are read in: the one chosen, else this PC's.</summary>
    public TimeZoneInfo TrackTimeZone =>
        _settings.TrackTimeZone is { } id && TryFindZone(id) is { } zone ? zone : TimeZoneInfo.Local;

    public int TrackClockErrorMinutes => _settings.TrackClockErrorMinutes;

    public int TrackMaxGapMinutes => _settings.TrackMaxGapMinutes;

    public TrackMatchOptions TrackOptions => new()
    {
        CameraTimeZone = TrackTimeZone,
        CameraClockError = TimeSpan.FromMinutes(_settings.TrackClockErrorMinutes),
        MaxGap = TimeSpan.FromMinutes(Math.Max(1, _settings.TrackMaxGapMinutes)),
    };

    public void SaveTrackSettings(TimeZoneInfo? zone, int clockErrorMinutes, int maxGapMinutes)
    {
        _settings.TrackTimeZone = zone is null || zone.Id == TimeZoneInfo.Local.Id ? null : zone.Id;
        _settings.TrackClockErrorMinutes = clockErrorMinutes;
        _settings.TrackMaxGapMinutes = Math.Clamp(maxGapMinutes, 1, 24 * 60);
        _settings.Save(SettingsPath);
    }

    private static TimeZoneInfo? TryFindZone(string id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return null;
        }
    }

    /// <summary>
    /// The lines the map draws under the photos around <paramref name="photo"/>: each recorded track for 4 hours
    /// before and after it, or without a track the geotagged photos of that time joined in time order (the
    /// route). Empty when there is nothing to draw. <paramref name="Leg"/> is set when the line is the leg a photo
    /// without a location got its red dot on.
    /// </summary>
    public async Task<(IReadOnlyList<IReadOnlyList<GeoPosition>> Lines, bool IsRoute, LocationGuess? Leg)> TrackLineAsync(PhotoItemViewModel? photo)
    {
        if (photo is null || TrackMatcher.PhotoUtc(photo.Photo, TrackOptions) is not { } utc)
            return (NoLines, false, null);
        var lines = await TrackLinesAsync(utc - TrackLineSpan, utc + TrackLineSpan);
        if (lines.Count > 0)
            return (lines, false, null);
        var points = (await GeoPointsAsync()).OrderBy(p => p.Utc).ToList();
        // A photo without a location gets its red dot on the straight leg from the geotagged photo just before it
        // to the one just after, however far apart they are: only that leg is drawn, with its length and time, so
        // it shows how far off the guess can be and where to look between the two.
        if (photo.Photo.Location is null)
        {
            // The same moment the red dot was worked out for (EstimateLocationsAsync), so the leg drawn is the
            // one the dot lies on: the tracks' time zone and clock settings are for matching tracks only.
            if (photo.Photo.DateTaken is { } taken &&
                LocationEstimate.Estimate(points, LocationEstimate.ToUtc(taken)) is { } guess && guess.Before.Utc < guess.After.Utc)
                return (new IReadOnlyList<GeoPosition>[] { new[] { guess.Before.Position, guess.After.Position } }, true, guess);
            return (NoLines, true, null);
        }
        var from = points.FindIndex(p => p.Utc >= utc - TrackLineSpan);
        var to = points.FindLastIndex(p => p.Utc <= utc + TrackLineSpan);
        if (from < 0)
            from = points.Count;
        var route = from <= to ? points.GetRange(from, to - from + 1).Select(p => p.Position).ToList() : new List<GeoPosition>();
        return (route.Count >= 2 ? new IReadOnlyList<GeoPosition>[] { route } : NoLines, true, null);
    }

    /// <summary>
    /// With no photo selected: the recorded tracks between the first and the last photo shown (a folder, an album,
    /// a month), an hour more on either side, so the map shows where the trip went. Empty without tracks then.
    /// </summary>
    public async Task<IReadOnlyList<IReadOnlyList<GeoPosition>>> TrackLinesForPhotosAsync(IEnumerable<IndexedPhoto> photos)
    {
        var options = TrackOptions;
        DateTime? first = null, last = null;
        foreach (var photo in photos)
        {
            if (TrackMatcher.PhotoUtc(photo, options) is not { } utc)
                continue;
            if (first is null || utc < first)
                first = utc;
            if (last is null || utc > last)
                last = utc;
        }
        if (first is not { } from || last is not { } to)
            return NoLines;
        return await TrackLinesAsync(from - TimeSpan.FromHours(1), to + TimeSpan.FromHours(1));
    }

    private static readonly IReadOnlyList<IReadOnlyList<GeoPosition>> NoLines = [];

    /// <summary>
    /// The recorded way between two photos taken a few kilometres apart (the slideshow's car or boat move): the points of the
    /// track with the most points between the two times, or empty without a track (the move then draws a plain arc).
    /// </summary>
    public async Task<IReadOnlyList<GeoPosition>> TripPathAsync(DateTime? from, DateTime? to)
    {
        if (from is not { } a || to is not { } b)
            return [];
        var zone = TrackOptions.CameraTimeZone ?? TimeZoneInfo.Local;
        DateTime Utc(DateTime t)
        {
            var unspecified = DateTime.SpecifyKind(t, DateTimeKind.Unspecified);
            return DateTime.SpecifyKind(unspecified - zone.GetUtcOffset(unspecified), DateTimeKind.Utc);
        }
        var (start, end) = (Utc(a), Utc(b));
        if (end < start)
            (start, end) = (end, start);
        var margin = TimeSpan.FromMinutes(5);
        var best = (await TracksAsync()).Select(t => t.Between(start - margin, end + margin)).OrderByDescending(p => p.Count).FirstOrDefault();
        return best is { Count: >= 2 } ? best.Select(p => p.Position).ToList() : [];
    }

    // One line per track, so two tracks of the same time (phone and watch) aren't joined into a zigzag.
    private async Task<IReadOnlyList<IReadOnlyList<GeoPosition>>> TrackLinesAsync(DateTime fromUtc, DateTime toUtc) =>
        (await TracksAsync()).Select(t => (IReadOnlyList<GeoPosition>)t.Between(fromUtc, toUtc).Select(p => p.Position).ToList())
                             .Where(line => line.Count >= 2).ToList();
}
