namespace PhotoGallery.Core.Housekeeping;

/// <summary>A <see cref="KeptModel{T}"/> of any kind, for going through them all.</summary>
public interface IKeptModel : IDisposable
{
    string Name { get; }

    bool IsLoaded { get; }

    bool ReleaseIfUnused(TimeSpan unusedFor);
}

/// <summary>
/// An AI model that is loaded when first needed and let go of once it has been left unused for a while. A loaded
/// model takes a lot of memory (the tagging model alone several hundred MB), so a model kept for the whole session
/// left the app at 1 GB or more while it sat idle (Lasse 2026-12-11).
/// </summary>
/// <remarks>
/// Every use holds a <see cref="Lease"/> for as long as it works with the model, so the model is never let go of
/// while a run is going. <see cref="ReleaseIfUnused"/> lets go of it only when nobody holds a lease and the last one
/// ended at least the given time ago.
/// </remarks>
public sealed class KeptModel<T> : IKeptModel where T : class, IDisposable
{
    private readonly Lock _gate = new();
    private readonly Func<long> _clock;
    private volatile T? _model;
    private int _users;
    private long _lastUse;
    private bool _dropWhenFree;

    /// <param name="name">What the model is for, for activity.log.</param>
    /// <param name="clock">Milliseconds, for tests; <see cref="Environment.TickCount64"/> by default.</param>
    public KeptModel(string name, Func<long>? clock = null)
    {
        Name = name;
        _clock = clock ?? (() => Environment.TickCount64);
    }

    public string Name { get; }

    /// <summary>Whether the model is loaded now (a quick look that never waits).</summary>
    public bool IsLoaded => _model is not null;

    /// <summary>
    /// The model, loaded with <paramref name="load"/> if it isn't yet (call off the UI thread: loading takes a
    /// moment). Dispose the lease when done with the model.
    /// </summary>
    public Lease Use(Func<T> load)
    {
        lock (_gate)
        {
            // Loading inside the lock: a second user waits for the one load instead of loading the model twice.
            _model ??= load();
            _users++;
            _lastUse = _clock();
            return new Lease(this, _model);
        }
    }

    private void Leave()
    {
        T? drop = null;
        lock (_gate)
        {
            _users--;
            _lastUse = _clock();
            if (_users == 0 && _dropWhenFree)
            {
                drop = _model;
                _model = null;
                _dropWhenFree = false;
            }
        }
        drop?.Dispose();
    }

    /// <summary>
    /// Lets go of the model when nobody uses it and the last use ended at least <paramref name="unusedFor"/> ago.
    /// Never waits: while the model is loading or in a lease change, it simply stays for now. True when let go of.
    /// </summary>
    public bool ReleaseIfUnused(TimeSpan unusedFor)
    {
        if (_model is null || !_gate.TryEnter())
            return false;
        T? drop = null;
        try
        {
            if (_model is not null && _users == 0 && _clock() - _lastUse >= (long)unusedFor.TotalMilliseconds)
            {
                drop = _model;
                _model = null;
            }
        }
        finally
        {
            _gate.Exit();
        }
        drop?.Dispose();
        return drop is not null;
    }

    /// <summary>After a failure: lets go of the model now, or as soon as the last use of it ends.</summary>
    public void Drop()
    {
        T? drop = null;
        lock (_gate)
        {
            if (_users > 0)
                _dropWhenFree = true;
            else
            {
                drop = _model;
                _model = null;
            }
        }
        drop?.Dispose();
    }

    /// <summary>When the app closes.</summary>
    public void Dispose()
    {
        T? drop;
        lock (_gate)
        {
            drop = _model;
            _model = null;
        }
        drop?.Dispose();
    }

    /// <summary>One use of the model; the model stays loaded until this is disposed.</summary>
    public sealed class Lease : IDisposable
    {
        private KeptModel<T>? _owner;

        internal Lease(KeptModel<T> owner, T model)
        {
            _owner = owner;
            Model = model;
        }

        public T Model { get; }

        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.Leave();
    }
}
