namespace PhotoGallery.Core.Library;

/// <summary>
/// Positions in a list, joined into runs of neighbours: selecting thousands of photos as a few runs takes the grid
/// a moment, while selecting them one by one made it report (and the info pane reload) once for every photo.
/// </summary>
public static class IndexRuns
{
    /// <summary>The runs of consecutive positions, in order. Repeats and negative positions are left out.</summary>
    public static IReadOnlyList<(int Start, int Length)> Of(IEnumerable<int> positions)
    {
        var sorted = positions.Where(i => i >= 0).Distinct().Order().ToList();
        var runs = new List<(int Start, int Length)>();
        foreach (var i in sorted)
        {
            if (runs.Count > 0 && runs[^1].Start + runs[^1].Length == i)
                runs[^1] = (runs[^1].Start, runs[^1].Length + 1);
            else
                runs.Add((i, 1));
        }
        return runs;
    }
}
