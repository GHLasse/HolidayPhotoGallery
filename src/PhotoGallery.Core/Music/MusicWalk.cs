namespace PhotoGallery.Core.Music;

/// <summary>What a scan has to do to bring the music index in line with the music folders.</summary>
public sealed record MusicScanPlan(IReadOnlyList<(string Path, string Root)> ToRead, IReadOnlyList<string> ToRemove, int Unchanged);

/// <summary>Finds the music files in the chosen folders and works out which ones need reading again.</summary>
public static class MusicWalk
{
    /// <summary>
    /// Every music file below a folder, in a stable order. Hidden-style folders (starting with a dot), the
    /// recycle bin and system folders are left out, like in the photo library.
    /// </summary>
    public static IEnumerable<string> Enumerate(string root)
    {
        if (!Directory.Exists(root))
            yield break;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var folder = pending.Pop();
            string[] files;
            string[] subfolders;
            try
            {
                files = Directory.GetFiles(folder);
                subfolders = Directory.GetDirectories(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
                if (MusicFilter.IsMusicFile(file) && !System.IO.Path.GetFileName(file).StartsWith("._", StringComparison.Ordinal))
                    yield return file;
            Array.Sort(subfolders, StringComparer.OrdinalIgnoreCase);
            for (var i = subfolders.Length - 1; i >= 0; i--)
            {
                var name = System.IO.Path.GetFileName(subfolders[i]);
                if (!name.StartsWith('.') && !name.StartsWith('$') && !name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase))
                    pending.Push(subfolders[i]);
            }
        }
    }

    /// <summary>
    /// Compares the files on disk with what the index holds. New files and ones whose size or date changed are to be
    /// read; indexed files that are gone, or whose folder is no longer chosen, are to be removed.
    /// </summary>
    public static MusicScanPlan Plan(IReadOnlyList<string> roots, IReadOnlyDictionary<string, (long Size, long Ticks, string Root)> known)
    {
        var toRead = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unchanged = 0;
        foreach (var root in roots)
        {
            foreach (var path in Enumerate(root))
            {
                if (!seen.Add(path))
                    continue; // inside two chosen folders: read once
                try
                {
                    var info = new FileInfo(path);
                    if (known.TryGetValue(path, out var was) && was.Size == info.Length && was.Ticks == info.LastWriteTimeUtc.Ticks)
                        unchanged++;
                    else
                        toRead.Add((path, root));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Gone while scanning: the next scan sees it.
                }
            }
        }
        // A folder that can't be reached now (an unplugged drive) keeps its songs in the index until it is back.
        var toRemove = known.Where(k => !seen.Contains(k.Key)
                                        && (!roots.Contains(k.Value.Root, StringComparer.OrdinalIgnoreCase) || Directory.Exists(k.Value.Root)))
                            .Select(k => k.Key).ToList();
        return new MusicScanPlan(toRead, toRemove, unchanged);
    }
}
