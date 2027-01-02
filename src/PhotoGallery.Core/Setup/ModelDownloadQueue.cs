namespace PhotoGallery.Core.Setup;

/// <summary>One model the queue fetches.</summary>
public sealed record ModelDownload(
    string Id,
    long Size,
    Func<bool> IsInstalled,
    Func<IProgress<double>, CancellationToken, Task> Download);

/// <summary>
/// Downloads models one after the other, smallest first, so that the first tools work soon. It waits while the
/// connection is metered and stops at the first failure (no connection); what was fetched is kept, and the next
/// <see cref="RunAsync"/> carries on. Not thread safe: use it from one thread (the app's UI thread).
/// </summary>
public sealed class ModelDownloadQueue(Func<bool> isMetered, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private static readonly TimeSpan MeteredCheck = TimeSpan.FromSeconds(30);

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private readonly List<ModelDownload> _pending = [];
    private CancellationTokenSource? _cancel;
    private long _total;
    private long _done;
    private double _current;

    /// <summary>The state or the progress changed.</summary>
    public event Action? Changed;

    public bool IsRunning => _cancel is not null;

    public bool IsWaitingForUnmetered { get; private set; }

    public int Count => _pending.Count;

    /// <summary>Share of all queued bytes that has arrived, 0 to 1.</summary>
    public double Progress => _total == 0 ? 1 : Math.Min(1, (_done + _current * (_pending.Count > 0 ? _pending[0].Size : 0)) / _total);

    /// <summary>Bytes of the models still queued.</summary>
    public long Remaining => _pending.Sum(m => m.Size);

    /// <summary>Adds the models that are neither installed nor queued already.</summary>
    public void Add(IEnumerable<ModelDownload> models)
    {
        foreach (var model in models)
        {
            if (!model.IsInstalled() && _pending.All(m => m.Id != model.Id))
            {
                _pending.Add(model);
                _total += model.Size;
            }
        }

        // The one being fetched stays in front.
        var from = IsRunning && _pending.Count > 0 ? 1 : 0;
        var sorted = _pending.Skip(from).OrderBy(m => m.Size).ToList();
        _pending.RemoveRange(from, sorted.Count);
        _pending.AddRange(sorted);
        Changed?.Invoke();
    }

    /// <summary>
    /// Fetches what is queued. True when the queue is empty at the end, false when stopped. A failed download is
    /// thrown to the caller and stays queued.
    /// </summary>
    public async Task<bool> RunAsync()
    {
        if (IsRunning)
        {
            return false;
        }

        using var cancel = _cancel = new CancellationTokenSource();
        try
        {
            while (_pending.Count > 0)
            {
                while (isMetered())
                {
                    SetWaiting(true);
                    await _delay(MeteredCheck, cancel.Token);
                }

                SetWaiting(false);
                var model = _pending[0];
                if (!model.IsInstalled())
                {
                    await model.Download(new Reporter(this), cancel.Token);
                }

                _pending.RemoveAt(0);
                _done += model.Size;
                _current = 0;
                Changed?.Invoke();
            }

            _done = _total = 0;
            return true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            _cancel = null;
            _current = 0;
            IsWaitingForUnmetered = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Stops the run; the queue keeps what is left.</summary>
    public void Stop() => _cancel?.Cancel();

    private void SetWaiting(bool waiting)
    {
        if (waiting != IsWaitingForUnmetered)
        {
            IsWaitingForUnmetered = waiting;
            Changed?.Invoke();
        }
    }

    // Reports arrive on the thread the download started on when that thread has a synchronisation context.
    private sealed class Reporter : IProgress<double>
    {
        private readonly ModelDownloadQueue _queue;
        private readonly SynchronizationContext? _context = SynchronizationContext.Current;

        public Reporter(ModelDownloadQueue queue) => _queue = queue;

        public void Report(double value)
        {
            if (_context is null)
            {
                Apply(value);
            }
            else
            {
                _context.Post(_ => Apply(value), null);
            }
        }

        private void Apply(double value)
        {
            // Only whole-percent steps, so the UI is not updated for every block.
            if (_queue.IsRunning && (int)(value * 100) != (int)(_queue._current * 100))
            {
                _queue._current = value;
                _queue.Changed?.Invoke();
            }
        }
    }
}
