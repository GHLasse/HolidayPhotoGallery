using PhotoGallery.Core.Albums;
using PhotoGallery.Core.Discover;
using PhotoGallery.Core.Library;

namespace PhotoGallery.App.ViewModels;

/// <summary>
/// The people graph (DS-3): who appears together, worked out by Core's <see cref="PeopleGraph"/> from the index in the
/// background and kept until the index, private mode or the hidden people change; laid out by
/// <see cref="ForceLayout"/>, also in the background, starting from where everyone was last time. Read-only and
/// local: nothing is written or sent.
/// </summary>
public sealed partial class MainViewModel
{
    private PeopleGraphData? _peopleGraph;
    private (long Change, bool Private, string Hidden) _peopleGraphKey, _peopleGraphWorkKey;
    private Task<PeopleGraphData>? _peopleGraphWork;
    private readonly Dictionary<string, (double X, double Y)> _graphPositions = new(StringComparer.CurrentCultureIgnoreCase);

    /// <summary>Who appears together, from the cache when nothing changed since it was last worked out.</summary>
    public async Task<PeopleGraphData> PeopleGraphAsync()
    {
        var hidden = HiddenPeople.ToList();
        var key = (await Task.Run(() => _index.ChangeCount), IsPrivateMode, string.Join('\n', hidden));
        if (_peopleGraph is { } cached && key == _peopleGraphKey)
            return cached;
        // Two asks at once (People page and Discover) share one piece of work.
        if (_peopleGraphWork is null || key != _peopleGraphWorkKey)
        {
            _peopleGraphWorkKey = key;
            _peopleGraphWork = BuildPeopleGraphAsync(hidden);
        }
        PeopleGraphData graph;
        try
        {
            graph = await _peopleGraphWork;
        }
        catch
        {
            _peopleGraphWork = null; // tried again next time
            throw;
        }
        (_peopleGraph, _peopleGraphKey) = (graph, key);
        return graph;
    }

    private async Task<PeopleGraphData> BuildPeopleGraphAsync(IReadOnlyList<string> hidden)
    {
        var folders = _settings.Folders.ToList();
        var (photos, albums) = await Task.Run(() =>
        {
            // The index leaves private photos out unless private mode is on.
            var all = _index.Search(new PhotoQuery()).Where(p => p.People.Count > 0 && !p.Rejected).ToList();
            var albumFolders = Album.LoadAll(folders, _index).Select(a => a.Folder).ToList();
            return (all, albumFolders);
        });
        // Bursts of similar shots of the same people count once: the same stacks as the grid's.
        var stackOf = await HighlightStacksAsync(photos.Where(p => p.People.Count > 1).ToList());
        return await Task.Run(() => PeopleGraph.Build(photos, p => stackOf.GetValueOrDefault(p.Path),
                                                       PeopleGraph.AlbumOrFolder(albums), hidden));
    }

    /// <summary>
    /// Lays out a graph in the background, from where everyone was last time (new people on a spiral). A hub (linked to
    /// nearly everyone) takes no part and ends up in the corner; the strongest links (the backbone) pull people
    /// together and friend groups are kept together. <paramref name="aspect"/> is the pane's width over its height.
    /// </summary>
    public Task<ForceLayout> LayOutAsync(PeopleGraphData graph, double aspect = 1.6)
    {
        var all = graph.Links();
        var hubs = GraphStructure.Hubs(graph.People.Count, all);
        var most = 1;
        for (var i = 0; i < graph.People.Count; i++)
        {
            if (!hubs[i])
                most = Math.Max(most, graph.People[i].Photos);
        }
        var radii = graph.People.Select((p, i) => 12 + 22 * Math.Sqrt((double)(hubs[i] ? most : p.Photos) / most)).ToList();
        var keep = GraphStructure.Backbone(graph.People.Count, all, hubs);
        var links = all.Where((_, k) => keep[k]).ToList();
        var groups = GraphStructure.Communities(graph.People.Count, all, hubs);
        var degree = new int[graph.People.Count];
        foreach (var (a, b, _) in all)
        {
            degree[a]++;
            degree[b]++;
        }
        var loose = degree.Select(d => d == 0).ToArray(); // in no photo with anyone else
        var start = graph.People.Select(p => _graphPositions.TryGetValue(p.Name, out var at) ? at : ((double X, double Y)?)null).ToList();
        // Started from a known layout it only needs to settle the changes, not to unfold from the spiral.
        var known = start.Count(s => s is not null);
        return Task.Run(() =>
        {
            var layout = new ForceLayout(radii, links, start, groups, hubs, loose) { Aspect = aspect };
            if (known > 0 && known >= start.Count * 0.8)
                layout.Alpha = 0.3;
            layout.Settle();
            layout.FitAspect();
            layout.PlaceLoose();
            layout.PlaceExcluded();
            return layout;
        });
    }

    /// <summary>Remembers where everyone is, so the graph looks the same next time.</summary>
    public void KeepGraphPositions(IReadOnlyDictionary<string, (double X, double Y)> positions)
    {
        foreach (var (name, at) in positions)
            _graphPositions[name] = at;
    }

    /// <summary>The graph shows only ties with at least this many shared photos.</summary>
    public int PeopleGraphMinShared
    {
        get => Math.Max(1, _settings.PeopleGraphMinShared);
        set
        {
            value = Math.Max(1, value);
            if (value == _settings.PeopleGraphMinShared)
                return;
            _settings.PeopleGraphMinShared = value;
            _settings.Save(SettingsPath);
        }
    }

    /// <summary>The graph draws only the strongest links of each person, not every link.</summary>
    public bool PeopleGraphStrongest
    {
        get => _settings.PeopleGraphStrongest;
        set
        {
            if (value == _settings.PeopleGraphStrongest)
                return;
            _settings.PeopleGraphStrongest = value;
            _settings.Save(SettingsPath);
        }
    }

    /// <summary>The graph shows everyone, not only the <see cref="PeopleGraph.DefaultPeopleShown"/> on the most photos.</summary>
    public bool PeopleGraphEveryone
    {
        get => _settings.PeopleGraphEveryone;
        set
        {
            if (value == _settings.PeopleGraphEveryone)
                return;
            _settings.PeopleGraphEveryone = value;
            _settings.Save(SettingsPath);
        }
    }

    // ---- People hidden from Discover and the graph ----

    /// <summary>People hidden from Discover and the graph, A–Z; their photos are not changed.</summary>
    public IReadOnlyList<string> HiddenPeople =>
        _settings.DiscoverHiddenPeople.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();

    public void SetPersonHidden(string name, bool hide)
    {
        name = name.Trim();
        var list = _settings.DiscoverHiddenPeople;
        var at = list.FindIndex(n => string.Equals(n, name, StringComparison.CurrentCultureIgnoreCase));
        if (hide == at >= 0 || name.Length == 0)
            return;
        if (hide)
            list.Add(name);
        else
            list.RemoveAt(at);
        _settings.Save(SettingsPath);
        _highlights = null;
        _peopleGraph = null;
        _peopleGraphWork = null;
    }

    /// <summary>Shows only the photos with both people (from a line of the graph).</summary>
    public void ShowOnlyPeople(string first, string second)
    {
        _isUpdatingPeople = true;
        foreach (var p in People)
        {
            p.IsSelected = string.Equals(p.Tag, first, StringComparison.CurrentCultureIgnoreCase) ||
                           string.Equals(p.Tag, second, StringComparison.CurrentCultureIgnoreCase);
        }
        _isUpdatingPeople = false;
        SelectedPeople = People.Where(p => p.IsSelected).Select(p => p.Tag).ToList();
    }
}
