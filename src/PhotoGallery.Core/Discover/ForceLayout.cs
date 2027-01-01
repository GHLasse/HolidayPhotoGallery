namespace PhotoGallery.Core.Discover;

/// <summary>
/// A force-directed ("gravity") layout for the people graph (DS-3), in the manner of d3-force and Obsidian's graph:
/// every dot pushes the others away, every link pulls its two ends together (stronger ties pull harder and sit
/// closer), and a weak pull to the middle keeps loose groups near. Plain arithmetic with no randomness: the same
/// people and ties always settle in the same place, so the layout looks the same between visits.
/// <para>
/// Worked out off the UI thread with <see cref="Settle"/>; while a dot is dragged the app calls <see cref="Step"/>
/// once a frame, with <see cref="AlphaTarget"/> raised so the neighbours follow, then lets it cool down again.
/// </para>
/// </summary>
public sealed class ForceLayout
{
    public const double AlphaMin = 0.001;

    /// <summary>The pull while a dot is being dragged (d3's usual 0.3).</summary>
    public const double DragHeat = 0.3;

    private static readonly double s_alphaDecay = 1 - Math.Pow(AlphaMin, 1.0 / 300); // about 300 steps to settle
    private const double VelocityKeep = 0.6;
    private const double Gap = 3; // between two dots, beyond their radii

    private readonly int[] _linkA, _linkB;
    private readonly double[] _linkDistance, _linkStrength, _linkBias;

    public ForceLayout(IReadOnlyList<double> radii, IReadOnlyList<(int A, int B, double Weight)> links,
                       IReadOnlyList<(double X, double Y)?>? start = null, IReadOnlyList<int>? groups = null, IReadOnlyList<bool>? excluded = null, IReadOnlyList<bool>? loose = null)
    {
        Count = radii.Count;
        Radius = radii.ToArray();
        X = new double[Count];
        Y = new double[Count];
        Vx = new double[Count];
        Vy = new double[Count];
        Fixed = new bool[Count];
        Excluded = new bool[Count];
        Loose = new bool[Count];
        Groups = new int[Count];
        for (var i = 0; i < Count; i++)
        {
            Excluded[i] = excluded is not null && i < excluded.Count && excluded[i];
            Loose[i] = loose is not null && i < loose.Count && loose[i] && !Excluded[i];
            Groups[i] = groups is not null && i < groups.Count ? groups[i] : -1;
        }

        // Where each dot starts: where it was last time, else on a sunflower spiral from the middle (biggest first).
        var golden = Math.PI * (3 - Math.Sqrt(5));
        for (var i = 0; i < Count; i++)
        {
            if (start is not null && i < start.Count && start[i] is { } at && double.IsFinite(at.X) && double.IsFinite(at.Y))
            {
                (X[i], Y[i]) = at;
                continue;
            }
            var r = 40 * Math.Sqrt(0.5 + i);
            X[i] = r * Math.Cos(i * golden);
            Y[i] = r * Math.Sin(i * golden);
        }

        var valid = links.Where(l => l.A != l.B && l.A >= 0 && l.B >= 0 && l.A < Count && l.B < Count && l.Weight > 0
                                     && !Excluded[l.A] && !Excluded[l.B]).ToList();
        var degree = new int[Count];
        foreach (var (a, b, _) in valid)
        {
            degree[a]++;
            degree[b]++;
        }
        var strongest = valid.Count == 0 ? 1 : valid.Max(l => l.Weight);
        _linkA = new int[valid.Count];
        _linkB = new int[valid.Count];
        _linkDistance = new double[valid.Count];
        _linkStrength = new double[valid.Count];
        _linkBias = new double[valid.Count];
        for (var k = 0; k < valid.Count; k++)
        {
            var (a, b, weight) = valid[k];
            // 0..1 on a square-root scale, so one couple with 400 photos does not make everyone else look the same.
            var share = Math.Sqrt(weight / strongest);
            _linkA[k] = a;
            _linkB[k] = b;
            _linkDistance[k] = Radius[a] + Radius[b] + 18 + 60 * (1 - share);
            _linkStrength[k] = (0.25 + 0.75 * share) / Math.Min(degree[a], degree[b]);
            _linkBias[k] = (double)degree[a] / (degree[a] + degree[b]);
        }
    }

    public int Count { get; }
    public double[] X { get; }
    public double[] Y { get; }
    public double[] Vx { get; }
    public double[] Vy { get; }
    public double[] Radius { get; }

    /// <summary>The friend group of each dot (-1 for none): members stay together and groups keep apart.</summary>
    public int[] Groups { get; }

    /// <summary>Dots that take no part in the forces, like a hub linked to everyone; see <see cref="PlaceExcluded"/>.</summary>
    public bool[] Excluded { get; }

    /// <summary>Dots with no link at all: out of the forces too, laid out in a block under everyone else (<see cref="PlaceLoose"/>).</summary>
    public bool[] Loose { get; }

    private bool Idle(int i) => Excluded[i] || Loose[i];

    /// <summary>Dots held in place, e.g. the one being dragged; the app sets its X and Y.</summary>
    public bool[] Fixed { get; }

    /// <summary>How lively the layout still is: 1 at the start, settled below <see cref="AlphaMin"/>.</summary>
    public double Alpha { get; set; } = 1;

    /// <summary>What <see cref="Alpha"/> heads for: 0 to cool down, <see cref="DragHeat"/> while dragging.</summary>
    public double AlphaTarget { get; set; }

    /// <summary>How hard the dots push each other away.</summary>
    public double Repulsion { get; set; } = 320;

    /// <summary>Dots further apart than this do not push each other at all (keeps far groups from inflating the picture).</summary>
    public double DistanceMax { get; set; } = 420;

    /// <summary>How hard the members of a group are drawn to their group's middle.</summary>
    public double Cohesion { get; set; } = 0.12;

    /// <summary>Width over height of the pane the graph is shown in: the pull to the middle is weaker along the longer side.</summary>
    public double Aspect { get; set; } = 1.6;

    /// <summary>The pull towards the middle, which keeps separate groups from drifting off.</summary>
    public double Gravity { get; set; } = 0.05;

    public bool IsSettled => Alpha < AlphaMin && AlphaTarget < AlphaMin;

    /// <summary>Runs until settled (or <paramref name="maxSteps"/>), off the UI thread.</summary>
    public void Settle(int maxSteps = 400, CancellationToken cancel = default)
    {
        for (var i = 0; i < maxSteps && !IsSettled; i++)
        {
            if ((i & 15) == 0)
                cancel.ThrowIfCancellationRequested();
            Step();
        }
    }

    /// <summary>Wakes the layout up again, e.g. when a dot is let go.</summary>
    public void Reheat(double alpha = 0.3) => Alpha = Math.Max(Alpha, alpha);

    /// <summary>One step of the simulation.</summary>
    public void Step()
    {
        Alpha += (AlphaTarget - Alpha) * s_alphaDecay;
        var alpha = Alpha;

        // Links pull their ends towards their length (d3's link force).
        for (var k = 0; k < _linkA.Length; k++)
        {
            int a = _linkA[k], b = _linkB[k];
            var dx = X[b] + Vx[b] - X[a] - Vx[a];
            var dy = Y[b] + Vy[b] - Y[a] - Vy[a];
            var length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-6)
            {
                (dx, dy) = (Nudge(a, b), Nudge(b, a));
                length = Math.Sqrt(dx * dx + dy * dy);
            }
            var pull = (length - _linkDistance[k]) / length * alpha * _linkStrength[k];
            dx *= pull;
            dy *= pull;
            var bias = _linkBias[k];
            Vx[b] -= dx * bias;
            Vy[b] -= dy * bias;
            Vx[a] += dx * (1 - bias);
            Vy[a] += dy * (1 - bias);
        }

        // Every dot pushes the others near it away, less with distance; dots never overlap. A grid keeps this quick:
        // only dots in neighbouring cells (one cell is DistanceMax wide) can be close enough to matter.
        var cell = Math.Max(1, DistanceMax);
        var cells = new Dictionary<(int, int), List<int>>();
        for (var i = 0; i < Count; i++)
        {
            if (Idle(i))
                continue;
            var key = ((int)Math.Floor(X[i] / cell), (int)Math.Floor(Y[i] / cell));
            if (!cells.TryGetValue(key, out var list))
                cells[key] = list = [];
            list.Add(i);
        }
        var near = new List<int>();
        for (var i = 0; i < Count; i++)
        {
            if (Idle(i))
                continue;
            near.Clear();
            var cx = (int)Math.Floor(X[i] / cell);
            var cy = (int)Math.Floor(Y[i] / cell);
            for (var gx = cx - 1; gx <= cx + 1; gx++)
            {
                for (var gy = cy - 1; gy <= cy + 1; gy++)
                {
                    if (!cells.TryGetValue((gx, gy), out var list))
                        continue;
                    foreach (var j in list)
                    {
                        if (j > i)
                            near.Add(j);
                    }
                }
            }
            near.Sort(); // the same order whatever the cells held
            foreach (var j in near)
            {
                var dx = X[j] - X[i];
                var dy = Y[j] - Y[i];
                var square = dx * dx + dy * dy;
                if (square < 1e-6)
                {
                    (dx, dy) = (Nudge(i, j), Nudge(j, i));
                    square = dx * dx + dy * dy;
                }
                if (square < DistanceMax * DistanceMax)
                {
                    var push = Repulsion * alpha / Math.Max(square, 25);
                    Vx[i] -= dx * push;
                    Vy[i] -= dy * push;
                    Vx[j] += dx * push;
                    Vy[j] += dy * push;
                }

                var room = Radius[i] + Radius[j] + Gap;
                if (square < room * room)
                {
                    var distance = Math.Sqrt(square);
                    var overlap = (room - distance) / distance * 0.7;
                    Vx[i] -= dx * overlap;
                    Vy[i] -= dy * overlap;
                    Vx[j] += dx * overlap;
                    Vy[j] += dy * overlap;
                }
            }
        }

        GroupForces(alpha);

        // The pull to the middle follows the shape of the pane: weaker along the longer side.
        var gravityX = Gravity / Math.Max(0.2, Aspect);
        for (var i = 0; i < Count; i++)
        {
            if (Fixed[i] || Idle(i))
            {
                Vx[i] = Vy[i] = 0;
                continue;
            }
            Vx[i] -= X[i] * gravityX * alpha;
            Vy[i] -= Y[i] * Gravity * alpha;
            Vx[i] *= VelocityKeep;
            Vy[i] *= VelocityKeep;
            X[i] += Vx[i];
            Y[i] += Vy[i];
        }
    }

    // Members drift to the middle of their group, and groups, as circles that grow with their size, push each other apart.
    private void GroupForces(double alpha)
    {
        if (Cohesion <= 0 && alpha <= 0)
            return;
        var sums = new Dictionary<int, (double X, double Y, int N)>();
        for (var i = 0; i < Count; i++)
        {
            if (Groups[i] < 0 || Idle(i))
                continue;
            var (sx, sy, n) = sums.GetValueOrDefault(Groups[i]);
            sums[Groups[i]] = (sx + X[i], sy + Y[i], n + 1);
        }
        var ids = sums.Where(g => g.Value.N >= 2).Select(g => g.Key).OrderBy(g => g).ToList();
        if (ids.Count == 0)
            return;
        var centre = ids.ToDictionary(g => g, g => (X: sums[g].X / sums[g].N, Y: sums[g].Y / sums[g].N, R: 26 * Math.Sqrt(sums[g].N)));
        for (var i = 0; i < Count; i++)
        {
            if (Groups[i] >= 0 && centre.TryGetValue(Groups[i], out var c) && !Idle(i))
            {
                Vx[i] += (c.X - X[i]) * Cohesion * alpha;
                Vy[i] += (c.Y - Y[i]) * Cohesion * alpha;
            }
        }
        for (var p = 0; p < ids.Count; p++)
        {
            for (var q = p + 1; q < ids.Count; q++)
            {
                var a = centre[ids[p]];
                var b = centre[ids[q]];
                var dx = b.X - a.X;
                var dy = b.Y - a.Y;
                var distance = Math.Sqrt(dx * dx + dy * dy);
                var room = a.R + b.R;
                if (distance >= room)
                    continue;
                if (distance < 1e-6)
                {
                    (dx, dy) = (Nudge(ids[p], ids[q]) + 0.01, Nudge(ids[q], ids[p]));
                    distance = Math.Sqrt(dx * dx + dy * dy);
                }
                var push = (room - distance) / distance * 0.12 * alpha;
                for (var i = 0; i < Count; i++)
                {
                    if (Idle(i))
                        continue;
                    if (Groups[i] == ids[p])
                    {
                        Vx[i] -= dx * push;
                        Vy[i] -= dy * push;
                    }
                    else if (Groups[i] == ids[q])
                    {
                        Vx[i] += dx * push;
                        Vy[i] += dy * push;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Stretches the picture sideways (faces stay round, nothing can start to overlap) so it is about as wide as the
    /// pane it is shown in, up to <paramref name="maxStretch"/> times; a round cloud in a wide pane leaves its sides empty.
    /// </summary>
    public void FitAspect(double maxStretch = 2.5)
    {
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        for (var i = 0; i < Count; i++)
        {
            if (Idle(i))
                continue;
            left = Math.Min(left, X[i] - Radius[i]);
            right = Math.Max(right, X[i] + Radius[i]);
            top = Math.Min(top, Y[i] - Radius[i]);
            bottom = Math.Max(bottom, Y[i] + Radius[i]);
        }
        if (left >= right || top >= bottom)
            return;
        var shape = (right - left) / (bottom - top);
        var want = Math.Max(0.2, Aspect);
        if (shape >= want * 0.9)
            return;
        var factor = Math.Min(maxStretch, want * 0.95 / shape);
        var middle = (left + right) / 2;
        for (var i = 0; i < Count; i++)
        {
            if (!Idle(i))
                X[i] = middle + (X[i] - middle) * factor;
        }
    }

    /// <summary>
    /// Lays the dots with no link at all out in rows under everyone else, as wide as the rest of the picture, so
    /// people who are in no photo with anyone are still there.
    /// </summary>
    public void PlaceLoose()
    {
        var loose = Enumerable.Range(0, Count).Where(i => Loose[i]).ToList();
        if (loose.Count == 0)
            return;
        double left = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        for (var i = 0; i < Count; i++)
        {
            if (Idle(i))
                continue;
            left = Math.Min(left, X[i] - Radius[i]);
            right = Math.Max(right, X[i] + Radius[i]);
            bottom = Math.Max(bottom, Y[i] + Radius[i]);
        }
        if (left >= right)
        {
            left = 0;
            right = 600;
            bottom = 0;
        }
        var cell = loose.Max(i => Radius[i]) * 2 + 10;
        var columns = Math.Max(1, (int)Math.Floor((right - left) / cell));
        var rows = (loose.Count + columns - 1) / columns;
        var used = Math.Min(columns, loose.Count);
        var start = (left + right) / 2 - used * cell / 2 + cell / 2;
        var top = bottom + 60 + cell / 2; // room for the name of the block above it
        for (var n = 0; n < loose.Count; n++)
        {
            X[loose[n]] = start + n % columns * cell;
            Y[loose[n]] = top + n / columns * cell;
            Vx[loose[n]] = Vy[loose[n]] = 0;
        }
        _ = rows;
    }

    /// <summary>
    /// Puts the dots left out of the layout (hubs) in the top-left corner of everyone else, one under the other, so
    /// "you" are in the picture without being the middle of it.
    /// </summary>
    public void PlaceExcluded()
    {
        double left = double.MaxValue, top = double.MaxValue;
        for (var i = 0; i < Count; i++)
        {
            if (Idle(i))
                continue;
            left = Math.Min(left, X[i] - Radius[i]);
            top = Math.Min(top, Y[i] - Radius[i]);
        }
        if (left == double.MaxValue)
        {
            left = 0;
            top = 0;
        }
        var y = top;
        for (var i = 0; i < Count; i++)
        {
            if (!Excluded[i])
                continue;
            X[i] = left - Radius[i] * 0.5;
            Y[i] = y - Radius[i] * 0.5;
            Vx[i] = Vy[i] = 0;
            y -= Radius[i] * 3.2 + 10; // room for the name under the face
        }
    }

    /// <summary>The area the dots cover, radii included.</summary>
    public (double Left, double Top, double Right, double Bottom) Bounds()
    {
        if (Count == 0)
            return (0, 0, 0, 0);
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        for (var i = 0; i < Count; i++)
        {
            left = Math.Min(left, X[i] - Radius[i]);
            top = Math.Min(top, Y[i] - Radius[i]);
            right = Math.Max(right, X[i] + Radius[i]);
            bottom = Math.Max(bottom, Y[i] + Radius[i]);
        }
        return (left, top, right, bottom);
    }

    /// <summary>The dot under a point, the top-most (last drawn) first, or -1.</summary>
    public int DotAt(double x, double y, double slack = 0)
    {
        for (var i = Count - 1; i >= 0; i--)
        {
            var dx = x - X[i];
            var dy = y - Y[i];
            var reach = Radius[i] + slack;
            if (dx * dx + dy * dy <= reach * reach)
                return i;
        }
        return -1;
    }

    /// <summary>The nearest link to a point within <paramref name="reach"/>, or -1; index into the links given.</summary>
    public static int LinkAt(double x, double y, IReadOnlyList<(double X1, double Y1, double X2, double Y2)> lines, double reach)
    {
        var best = -1;
        var bestDistance = reach * reach;
        for (var k = 0; k < lines.Count; k++)
        {
            var (x1, y1, x2, y2) = lines[k];
            var dx = x2 - x1;
            var dy = y2 - y1;
            var square = dx * dx + dy * dy;
            var t = square < 1e-9 ? 0 : Math.Clamp(((x - x1) * dx + (y - y1) * dy) / square, 0, 1);
            var px = x1 + t * dx - x;
            var py = y1 + t * dy - y;
            var distance = px * px + py * py;
            if (distance <= bestDistance)
            {
                bestDistance = distance;
                best = k;
            }
        }
        return best;
    }

    // A tiny, fixed push apart for two dots on the same spot (d3 uses a random jiggle; this stays repeatable).
    private static double Nudge(int a, int b) => ((a * 7919 + b * 104729) % 17 - 8) * 1e-3 + 1e-4;
}
