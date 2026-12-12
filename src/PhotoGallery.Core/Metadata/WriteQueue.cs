using PhotoGallery.Core.Library;

namespace PhotoGallery.Core.Metadata;

/// <summary>
/// The info pane's edits waiting to be written into their files (Lasse 2026-12-01). A file only gets a write when
/// the edit changes something in it, and a file with a write still waiting takes a later edit into that same write,
/// so removing three tags from a group, one after another, writes each file once.
/// </summary>
/// <typeparam name="TItem">What the caller keeps with each file (the photo on screen).</typeparam>
/// <typeparam name="TJob">One save the user made, reported once all its files are written.</typeparam>
public sealed class WriteQueue<TItem, TJob> where TJob : class
{
    private sealed class Entry(TItem item, string path, MetadataChanges changes)
    {
        public TItem Item { get; set; } = item;
        public string Path { get; } = path;
        public MetadataChanges Changes { get; set; } = changes;
        public List<TJob> Jobs { get; } = [];
    }

    private sealed class JobState(int files)
    {
        public int Files { get; } = files;
        public int Left { get; set; } = files;
        public List<string> Failures { get; } = [];
    }

    private readonly LinkedList<Entry> _waiting = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<TJob, JobState> _jobs = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Entry> _writing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Files still to write, not counting those being written.</summary>
    public int Count => _waiting.Count;

    /// <summary>Whether a write is waiting for this file (so reading it back now would show an older state).</summary>
    public bool IsWaiting(string path) => _byPath.ContainsKey(path);

    /// <summary>Whether the file is being written or has a write waiting.</summary>
    public bool Holds(string path) =>
        IsWaiting(path) || _writing.ContainsKey(path);

    /// <summary>
    /// Queues a save; edits that change nothing are left out. Returns how many files it will write (0: nothing to
    /// do, and the job is never reported).
    /// </summary>
    public int Add(TJob job, IEnumerable<(TItem Item, string Path, MetadataChanges Changes)> edits)
    {
        var files = 0;
        foreach (var (item, path, changes) in edits)
        {
            if (changes.IsEmpty)
                continue;
            if (_byPath.TryGetValue(path, out var node))
            {
                var entry = node.Value;
                entry.Item = item;
                entry.Changes = PhotoEdits.Combine(entry.Changes, changes);
                if (!entry.Jobs.Contains(job))
                {
                    entry.Jobs.Add(job);
                    files++;
                }
            }
            else
            {
                var entry = new Entry(item, path, changes);
                entry.Jobs.Add(job);
                _byPath[path] = _waiting.AddLast(entry);
                files++;
            }
        }
        if (files > 0)
            _jobs[job] = new JobState(files);
        return files;
    }

    /// <summary>The next file to write, with every edit queued for it so far.</summary>
    public bool TryTake(out TItem item, out string path, out MetadataChanges changes)
    {
        if (_writing.Count > 0)
            throw new InvalidOperationException("Finish the file being written first.");
        if (TakeBatch(1) is not [var first])
        {
            (item, path, changes) = (default!, "", new MetadataChanges());
            return false;
        }
        (item, path, changes) = first;
        return true;
    }

    /// <summary>
    /// Up to <paramref name="max"/> files to write side by side, each with every edit queued for it so far. A file
    /// still being written stays waiting, so it is never written twice at the same time.
    /// </summary>
    public IReadOnlyList<(TItem Item, string Path, MetadataChanges Changes)> TakeBatch(int max)
    {
        var taken = new List<(TItem, string, MetadataChanges)>();
        for (var node = _waiting.First; node is not null && taken.Count < max;)
        {
            var next = node.Next;
            var entry = node.Value;
            if (!_writing.ContainsKey(entry.Path))
            {
                _waiting.Remove(node);
                _byPath.Remove(entry.Path);
                _writing[entry.Path] = entry;
                taken.Add((entry.Item, entry.Path, entry.Changes));
            }
            node = next;
        }
        return taken;
    }

    /// <summary>
    /// The file taken last is written (or failed with <paramref name="failure"/>). Returns the saves that are now
    /// complete, with their number of files and the failures among them.
    /// </summary>
    public IReadOnlyList<(TJob Job, int Files, IReadOnlyList<string> Failures)> Done(string? failure = null) =>
        _writing.Count == 1 ? Done(_writing.Keys.First(), failure) : throw new InvalidOperationException("Say which file is written.");

    /// <summary>
    /// The file <paramref name="path"/> is written (or failed with <paramref name="failure"/>). Returns the saves
    /// that are now complete, with their number of files and the failures among them.
    /// </summary>
    public IReadOnlyList<(TJob Job, int Files, IReadOnlyList<string> Failures)> Done(string path, string? failure)
    {
        if (!_writing.Remove(path, out var entry))
            throw new InvalidOperationException("No file is being written.");
        var finished = new List<(TJob, int, IReadOnlyList<string>)>();
        foreach (var job in entry.Jobs)
        {
            var state = _jobs[job];
            if (failure is not null)
                state.Failures.Add(failure);
            if (--state.Left == 0)
            {
                _jobs.Remove(job);
                finished.Add((job, state.Files, state.Failures));
            }
        }
        return finished;
    }
}
