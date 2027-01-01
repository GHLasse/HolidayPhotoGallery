namespace PhotoGallery.Core.Discover;

/// <summary>
/// The structure of the people graph (DS-3), worked out on plain numbers so it can be tested without photos:
/// who is a hub (someone in photos with nearly everybody, like the owner of the library), which links are the
/// strongest ones worth drawing by default, and which friend groups the people fall into.
/// </summary>
public static class GraphStructure
{
    /// <summary>A hub is linked to more than this share of everyone else.</summary>
    public const double HubShare = 0.4;

    /// <summary>With fewer people than this there is no hub: in a tiny graph everybody is linked to everybody.</summary>
    /// <summary>In networks with fewer linked people nobody is taken out: there is room to draw everyone's links.</summary>
    public const int HubMinPeople = 30;

    /// <summary>The strongest links kept for each person in the default view.</summary>
    public const int BackbonePerPerson = 3;

    /// <summary>A link this strong (square-root share of the strongest one) is kept even when it is not in anyone's top few.</summary>
    public const double BackboneShare = 0.5;

    /// <summary>
    /// Who is a hub: linked to more than <paramref name="share"/> of everyone else. A hub is the middle of every
    /// star and would turn the graph into a starburst, so it takes no part in the layout.
    /// </summary>
    public static bool[] Hubs(int count, IReadOnlyList<(int A, int B, double Weight)> links, double share = HubShare, int minPeople = HubMinPeople)
    {
        var hubs = new bool[count];
        var degree = new int[count];
        var seen = new HashSet<(int, int)>();
        foreach (var (a, b, weight) in links)
        {
            if (a == b || a < 0 || b < 0 || a >= count || b >= count || weight <= 0 || !seen.Add((Math.Min(a, b), Math.Max(a, b))))
                continue;
            degree[a]++;
            degree[b]++;
        }
        var linked = degree.Count(d => d > 0); // people with no link at all do not count: they cannot make anyone a hub
        if (linked < minPeople)
            return hubs;
        for (var i = 0; i < count; i++)
            hubs[i] = degree[i] > share * (linked - 1);
        return hubs;
    }

    /// <summary>
    /// The links worth drawing by default: each person's <paramref name="perPerson"/> strongest, plus any link whose
    /// square-root share of the strongest one is above <paramref name="share"/>. Every person with a link keeps at
    /// least their strongest one, so nobody is cut off. Links of people flagged in <paramref name="skip"/> (hubs)
    /// are left out and do not count for anyone. Returns, per link, whether it is kept.
    /// </summary>
    public static bool[] Backbone(int count, IReadOnlyList<(int A, int B, double Weight)> links, bool[]? skip = null,
                                  int perPerson = BackbonePerPerson, double share = BackboneShare)
    {
        var keep = new bool[links.Count];
        var perNode = new List<int>[count];
        double strongest = 0;
        for (var k = 0; k < links.Count; k++)
        {
            var (a, b, weight) = links[k];
            if (a == b || a < 0 || b < 0 || a >= count || b >= count || weight <= 0 || skip?[a] == true || skip?[b] == true)
                continue;
            (perNode[a] ??= []).Add(k);
            (perNode[b] ??= []).Add(k);
            strongest = Math.Max(strongest, weight);
        }
        for (var i = 0; i < count; i++)
        {
            if (perNode[i] is not { } list)
                continue;
            // Strongest first; equal ones in the order given, so the result is repeatable.
            foreach (var k in list.OrderByDescending(k => links[k].Weight).ThenBy(k => k).Take(Math.Max(1, perPerson)))
                keep[k] = true;
        }
        if (strongest > 0)
        {
            for (var k = 0; k < links.Count; k++)
            {
                if (!keep[k] && links[k].Weight > 0 && Math.Sqrt(links[k].Weight / strongest) > share
                    && skip?[links[k].A] != true && skip?[links[k].B] != true)
                    keep[k] = true;
            }
        }
        return keep;
    }

    /// <summary>
    /// Friend groups by Louvain modularity on the weighted links, the same answer every time. People linked to no
    /// one (and those flagged in <paramref name="skip"/>, the hubs) get -1; the others get 0, 1, 2… by first appearance.
    /// </summary>
    public static int[] Communities(int count, IReadOnlyList<(int A, int B, double Weight)> links, bool[]? skip = null, double resolution = 1.0)
    {
        var result = new int[count];
        Array.Fill(result, -1);
        var adjacency = new SortedDictionary<int, double>[count];
        for (var i = 0; i < count; i++)
            adjacency[i] = new SortedDictionary<int, double>();
        foreach (var (a, b, weight) in links)
        {
            if (a == b || a < 0 || b < 0 || a >= count || b >= count || weight <= 0 || skip?[a] == true || skip?[b] == true)
                continue;
            adjacency[a][b] = adjacency[a].GetValueOrDefault(b) + weight;
            adjacency[b][a] = adjacency[b].GetValueOrDefault(a) + weight;
        }

        var members = Enumerable.Range(0, count).Where(i => adjacency[i].Count > 0).ToList();
        if (members.Count == 0)
            return result;

        // Level 0 works on the linked people; each later level on the groups found so far.
        var nodeOf = new int[count]; // original person -> node at the current level
        Array.Fill(nodeOf, -1);
        var level = new List<SortedDictionary<int, double>>();
        for (var m = 0; m < members.Count; m++)
        {
            nodeOf[members[m]] = m;
            level.Add(new SortedDictionary<int, double>(adjacency[members[m]].ToDictionary(p => 0 + members.BinarySearch(p.Key), p => p.Value)));
        }

        while (true)
        {
            var group = LocalMoves(level, resolution, out var moved);
            if (!moved)
                break;
            // Renumber the groups by first appearance and fold the graph into one node per group.
            var renumber = new Dictionary<int, int>();
            var groupOf = new int[level.Count];
            for (var i = 0; i < level.Count; i++)
            {
                if (!renumber.TryGetValue(group[i], out var id))
                    renumber[group[i]] = id = renumber.Count;
                groupOf[i] = id;
            }
            var next = new List<SortedDictionary<int, double>>();
            for (var g = 0; g < renumber.Count; g++)
                next.Add(new SortedDictionary<int, double>());
            for (var i = 0; i < level.Count; i++)
            {
                foreach (var (j, weight) in level[i])
                    next[groupOf[i]][groupOf[j]] = next[groupOf[i]].GetValueOrDefault(groupOf[j]) + weight;
            }
            foreach (var i in members)
                nodeOf[i] = groupOf[nodeOf[i]];
            if (next.Count == level.Count)
                break;
            level = next;
        }

        var final = new Dictionary<int, int>();
        foreach (var i in members)
        {
            if (!final.TryGetValue(nodeOf[i], out var id))
                final[nodeOf[i]] = id = final.Count;
            result[i] = id;
        }
        return result;
    }

    // One round of Louvain's first phase: people move to the neighbouring group that raises modularity most.
    private static int[] LocalMoves(List<SortedDictionary<int, double>> graph, double resolution, out bool movedAny)
    {
        var n = graph.Count;
        var group = Enumerable.Range(0, n).ToArray();
        var degree = new double[n];
        double twiceTotal = 0;
        for (var i = 0; i < n; i++)
        {
            foreach (var (j, weight) in graph[i])
                degree[i] += weight; // a folded group's inner links sit on its own node, already counted from both ends
            twiceTotal += degree[i];
        }
        var groupDegree = (double[])degree.Clone();
        movedAny = false;
        if (twiceTotal <= 0)
            return group;

        var improved = true;
        for (var pass = 0; improved && pass < 50; pass++)
        {
            improved = false;
            for (var i = 0; i < n; i++)
            {
                var toGroup = new SortedDictionary<int, double>();
                foreach (var (j, weight) in graph[i])
                {
                    if (j != i)
                        toGroup[group[j]] = toGroup.GetValueOrDefault(group[j]) + weight;
                }
                var home = group[i];
                groupDegree[home] -= degree[i];
                var best = home;
                var bestGain = toGroup.GetValueOrDefault(home) - resolution * groupDegree[home] * degree[i] / twiceTotal;
                foreach (var (candidate, weight) in toGroup)
                {
                    var gain = weight - resolution * groupDegree[candidate] * degree[i] / twiceTotal;
                    if (gain > bestGain + 1e-12)
                    {
                        bestGain = gain;
                        best = candidate;
                    }
                }
                groupDegree[best] += degree[i];
                if (best != home)
                {
                    group[i] = best;
                    improved = true;
                    movedAny = true;
                }
            }
        }
        return group;
    }
}
