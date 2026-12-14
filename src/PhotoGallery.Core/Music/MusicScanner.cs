namespace PhotoGallery.Core.Music;

/// <summary>Brings the music index in line with the chosen music folders, one file at a time so a caller can pause between files.</summary>
public static class MusicScanner
{
    /// <summary>
    /// Scans the folders. New and changed files are read (tags and length), files that are gone are removed, and
    /// files that didn't change are left alone. <paramref name="beforeFile"/> runs before each file is read; the
    /// app uses it to wait its turn among the background jobs and to pause while the user is working.
    /// <paramref name="progress"/> gets (file being read, files to read in all).
    /// </summary>
    public static async Task<MusicScanPlan> ScanAsync(MusicIndex index, IReadOnlyList<string> roots,
        Func<Task<IDisposable?>>? beforeFile = null, Action<int, int>? progress = null, CancellationToken cancel = default)
    {
        var plan = await Task.Run(() => MusicWalk.Plan(roots, index.GetKnown()), cancel);
        if (plan.ToRemove.Count > 0)
            await Task.Run(() => index.Remove(plan.ToRemove), cancel);
        var n = 0;
        foreach (var (path, root) in plan.ToRead)
        {
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(++n, plan.ToRead.Count);
            using var turn = beforeFile is null ? null : await beforeFile();
            var track = await Task.Run(() => MusicTagReader.Read(path, root), cancel);
            await Task.Run(() => index.Save(track), cancel);
        }
        return plan;
    }
}
