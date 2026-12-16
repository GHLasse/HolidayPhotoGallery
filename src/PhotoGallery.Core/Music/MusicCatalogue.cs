using System.Text.Json;

namespace PhotoGallery.Core.Music;

/// <summary>
/// The built-in songs, read from <c>tracks.json</c> in the app's music folder. Songs whose file hasn't arrived
/// (null or missing) are in the list but have no path, so they are never chosen.
/// </summary>
public sealed class MusicCatalogue : ISongSource
{
    private readonly string _folder;

    public MusicCatalogue(string folder, IReadOnlyList<Song> tracks)
    {
        _folder = folder;
        Tracks = tracks;
    }

    public IReadOnlyList<Song> Tracks { get; }

    public string? PathOf(Song track)
    {
        if (track.File is not { Length: > 0 } file)
            return null;
        if (track.Source == MusicSources.Folder) // the user's own song: its file is a full path anywhere
            return System.IO.File.Exists(file) ? file : null;
        var path = Path.GetFullPath(Path.Combine(_folder, file));
        return path.StartsWith(Path.GetFullPath(_folder), StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(path) ? path : null;
    }

    /// <summary>Reads <c>tracks.json</c> from a folder; an empty catalogue when it is missing or broken.</summary>
    public static MusicCatalogue Load(string folder)
    {
        try
        {
            var json = System.IO.File.ReadAllText(Path.Combine(folder, "tracks.json"));
            return new MusicCatalogue(folder, Parse(json));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new MusicCatalogue(folder, []);
        }
    }

    public static IReadOnlyList<Song> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<Song>();
        foreach (var t in doc.RootElement.GetProperty("tracks").EnumerateArray())
        {
            list.Add(new Song(
                Str(t, "id") ?? "", Str(t, "source") ?? MusicSources.Lyria, Str(t, "file"), Str(t, "theme") ?? "",
                Str(t, "title") ?? "", Str(t, "composer") ?? "", Str(t, "licence") ?? "",
                t.TryGetProperty("durationSec", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0,
                Strings(t, "mood"), Strings(t, "countries"), Strings(t, "tags"), Str(t, "role"),
                t.TryGetProperty("pending", out var p) && p.ValueKind == JsonValueKind.True));
        }
        return list;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string[] Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray()
            : [];
}
