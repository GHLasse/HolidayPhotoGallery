using System.Text.Json;

namespace PhotoGallery.Core.Music;

/// <summary>One mood: a music phrase's CLAP text vector, and the phrase the photos' picture model is asked about.</summary>
public sealed record Mood(string Id, string MusicPhrase, float[] Vector, string PhotoPrompt);

/// <summary>
/// The 14 moods songs and photos are both measured against. The music side comes ready from the model pack
/// (<c>moods.json</c>: phrases with their precomputed CLAP text vectors, so the text half of CLAP isn't needed); the
/// photo side is a phrase per mood for the picture model that tags photos.
/// </summary>
public sealed class MoodSet
{
    public IReadOnlyList<Mood> Moods { get; }

    /// <summary>Fingerprints of the built-in songs by their id (tracks.json), made when the pack was built.</summary>
    public IReadOnlyDictionary<string, float[]> BuiltInSongs { get; }

    private MoodSet(IReadOnlyList<Mood> moods, IReadOnlyDictionary<string, float[]> songs)
    {
        Moods = moods;
        BuiltInSongs = songs;
    }

    public IReadOnlyList<float[]> Vectors => Moods.Select(m => m.Vector).ToList();

    /// <summary>What the picture model is asked for each mood (same ids as moods.json).</summary>
    public static readonly IReadOnlyDictionary<string, string> PhotoPrompts = new Dictionary<string, string>
    {
        ["calm"] = "this is a photo of a calm, peaceful place with soft light.",
        ["happy"] = "this is a photo of happy people smiling in the sun.",
        ["energetic"] = "this is a photo of fast action, sport or adventure.",
        ["party"] = "this is a photo of a party with dancing and a crowd at night.",
        ["festive"] = "this is a photo of a festival, a celebration or fireworks.",
        ["romantic"] = "this is a photo of a romantic couple, a sunset or candlelight.",
        ["epic"] = "this is a photo of a grand mountain landscape or a huge building.",
        ["adventure"] = "this is a photo of a traveller on a trip in the wild, hiking or exploring.",
        ["playful"] = "this is a photo of children playing.",
        ["nostalgic"] = "this is a photo of an old faded photograph of the past.",
        ["sad"] = "this is a photo of a grave, a funeral or a person crying.",
        ["mysterious"] = "this is a photo of a foggy, dark forest or a dim old place.",
        ["dreamy"] = "this is a photo of a calm sea at dawn, clouds or soft mist.",
        ["urban"] = "this is a photo of a modern city street with traffic and neon lights.",
    };

    public static MoodSet Load(string path)
    {
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new MoodSet([], new Dictionary<string, float[]>());
        }
    }

    public static MoodSet Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        static float[] Vector(JsonElement e) => e.EnumerateArray().Select(x => x.GetSingle()).ToArray();
        var moods = root.GetProperty("moods").EnumerateArray().Select(m =>
        {
            var id = m.GetProperty("id").GetString() ?? "";
            return new Mood(id, m.GetProperty("musicPhrase").GetString() ?? "", MoodProfile.Normalise(Vector(m.GetProperty("vector"))),
                            PhotoPrompts.GetValueOrDefault(id, ""));
        }).ToList();
        var songs = new Dictionary<string, float[]>();
        if (root.TryGetProperty("builtInSongs", out var built))
            foreach (var p in built.EnumerateObject())
                songs[p.Name] = Vector(p.Value);
        return new MoodSet(moods, songs);
    }

    /// <summary>The mood shares of a song fingerprint.</summary>
    public MoodProfile ProfileOf(float[] embedding) => MoodProfile.FromEmbeddings([embedding], Vectors);
}
