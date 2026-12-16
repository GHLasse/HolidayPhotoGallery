namespace PhotoGallery.Core.Music;

/// <summary>
/// How much of each mood a song (or a set of photos) has: shares that add up to 1, in the order of the mood list
/// (<see cref="MoodSet"/>). A song's shares come from its audio embedding against the mood phrases' text vectors;
/// the photos' shares from their picture vectors against the same moods' photo phrases.
/// </summary>
public sealed record MoodProfile(IReadOnlyList<float> Shares)
{
    /// <summary>CLAP's learned scale on the similarities before the softmax.</summary>
    public const float Sharpness = 100f;

    /// <summary>Shares from similarities (embedding · mood vector, both unit length) with a softmax.</summary>
    public static MoodProfile FromSimilarities(IReadOnlyList<float> similarities, float sharpness = Sharpness)
    {
        if (similarities.Count == 0)
            return new MoodProfile([]);
        var max = similarities.Max();
        var e = similarities.Select(s => Math.Exp((s - max) * sharpness)).ToArray();
        var sum = e.Sum();
        return new MoodProfile(e.Select(v => (float)(v / sum)).ToArray());
    }

    /// <summary>Profile of a song from the embeddings of its windows: their similarities are averaged, then softmaxed.</summary>
    public static MoodProfile FromEmbeddings(IReadOnlyList<float[]> embeddings, IReadOnlyList<float[]> moodVectors)
    {
        if (embeddings.Count == 0 || moodVectors.Count == 0)
            return new MoodProfile([]);
        var sims = new float[moodVectors.Count];
        foreach (var embedding in embeddings)
        {
            var unit = Normalise(embedding);
            for (var m = 0; m < moodVectors.Count; m++)
                sims[m] += Dot(unit, moodVectors[m]) / embeddings.Count;
        }
        return FromSimilarities(sims);
    }

    /// <summary>How well a song suits the photos: the overlap of the two profiles (0 to 1; 1 when all in the same mood).</summary>
    public static float Fit(MoodProfile photos, MoodProfile song)
    {
        if (photos.Shares.Count == 0 || photos.Shares.Count != song.Shares.Count)
            return 0;
        float sum = 0;
        for (var i = 0; i < photos.Shares.Count; i++)
            sum += Math.Min(photos.Shares[i], song.Shares[i]);
        return sum;
    }

    /// <summary>Packs the shares for the music index (one byte per mood, 0-255).</summary>
    public byte[] ToBytes() => Shares.Select(s => (byte)Math.Round(Math.Clamp(s, 0, 1) * 255)).ToArray();

    public static MoodProfile FromBytes(ReadOnlySpan<byte> bytes)
    {
        var shares = new float[bytes.Length];
        for (var i = 0; i < shares.Length; i++)
            shares[i] = bytes[i] / 255f;
        return new MoodProfile(shares);
    }

    public static float[] Normalise(float[] v)
    {
        double sum = 0;
        foreach (var x in v)
            sum += x * x;
        var norm = (float)Math.Sqrt(sum);
        return norm == 0 ? v : v.Select(x => x / norm).ToArray();
    }

    private static float Dot(float[] a, float[] b)
    {
        float sum = 0;
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
            sum += a[i] * b[i];
        return sum;
    }
}
