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
    private Entry? _writing;

    /// <summary>Files still to write, not counting the one being written.</summary>
    public int Count => _waiting.Count;

    /// <summary>Whether a write is waiting for this file (so reading it back now would show an older state).</summary>
    public bool IsWaiting(string path) => _byPath.ContainsKey(path);

    /// <summary>Whether the file is being written or has a write waiting.</summary>
    public bool Holds(string path) =>
        IsWaiting(path) || string.Equals(_writing?.Path, path, StringComparison.OrdinalIgnoreCase);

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
        if (_writing is not null)
            throw new InvalidOperationException("Finish the file being written first.");
        if (_waiting.First is not { } first)
        {
            (item, path, changes) = (default!, "", new MetadataChanges());
            return false;
        }
        _waiting.RemoveFirst();
        _byPath.Remove(first.Value.Path);
        _writing = first.Value;
        (item, path, changes) = (first.Value.Item, first.Value.Path, first.Value.Changes);
        return true;
    }

    /// <summary>
    /// The file taken last is written (or failed with <paramref name="failure"/>). Returns the saves that are now
    /// complete, with their number of files and the failures among them.
    /// </summary>
    public IReadOnlyList<(TJob Job, int Files, IReadOnlyList<string> Failures)> Done(string? failure = null)
    {
        var entry = _writing ?? throw new InvalidOperationException("No file is being written.");
        _writing = null;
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
