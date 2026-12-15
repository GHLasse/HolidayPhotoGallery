namespace PhotoGallery.Core.Discover;

/// <summary>
/// The order of the endless show on Discover: all highlights in random order, then again in a new random order, and so on, so
/// no photo comes twice before all others have been shown. A photo never follows itself where two rounds meet.
/// </summary>
public static class EndlessShow
{
    /// <summary>How many slides an endless show holds at least (about eight hours at 5 seconds a photo).</summary>
    public const int MinSlides = 6000;

    public static IReadOnlyList<T> Order<T>(IReadOnlyList<T> items, Random random, int minSlides = MinSlides)
        where T : class
    {
        var result = new List<T>();
        if (items.Count == 0)
            return result;
        var round = items.ToList();
        while (result.Count < minSlides)
        {
            for (var i = round.Count - 1; i > 0; i--)
            {
                var j = random.Next(i + 1);
                (round[i], round[j]) = (round[j], round[i]);
            }
            if (result.Count > 0 && round.Count > 1 && ReferenceEquals(round[0], result[^1]))
                (round[0], round[^1]) = (round[^1], round[0]);
            result.AddRange(round);
            if (items.Count == 1 && result.Count >= minSlides)
                break;
        }
        return result;
    }
}
