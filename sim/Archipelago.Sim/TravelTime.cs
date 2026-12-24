using System.Globalization;
using Npgsql;

namespace Archipelago.Sim;

/// <summary>One physical corridor, as loaded from loc.path_edge.</summary>
public sealed record PathEdge(
    string FromNode, string ToNode, string Kind, double LengthM, double? CapacityPerHour)
{
    /// <summary>
    /// The resource key. An aisle segment is ONE piece of floor regardless of
    /// which way a truck is driving down it, and loc.path_edge stores each
    /// corridor exactly once (207 rows, zero of which have a reverse twin —
    /// verified by query). Keying the contention resource on the unordered
    /// pair is what makes a northbound and a southbound truck collide instead
    /// of passing through each other.
    /// </summary>
    public string SegmentKey => string.CompareOrdinal(FromNode, ToNode) <= 0
        ? FromNode + "|" + ToNode
        : ToNode + "|" + FromNode;
}

/// <summary>
/// loc.path_node + loc.path_edge as an in-memory undirected graph, with
/// shortest paths by length_m.
///
/// UNDIRECTED on purpose. The generator emitted one row per corridor; a
/// directed reading of that data would make the building a one-way system in
/// which no forklift can ever return from a rack face, which is not a
/// warehouse.
/// </summary>
public sealed class PathGraph
{
    private readonly Dictionary<string, List<PathEdge>> _adj = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Floor, double X, double Y, double Z)> _nodes
        = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<PathEdge>[]> _cache = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private readonly List<GraphNode> _nodeRows = new();

    public int NodeCount => _nodes.Count;
    public int EdgeCount { get; private set; }
    public IReadOnlyList<PathEdge> AllEdges { get; private set; } = Array.Empty<PathEdge>();

    /// <summary>
    /// Loads the graph for one site.
    ///
    /// x_m / y_m / z_m, never px/py/pz. loc.path_node does not even carry
    /// presentation columns — only loc.slot does — but the column list is
    /// written out explicitly rather than SELECT *, so that the day somebody
    /// adds px_m to path_node this query does not silently start to lie.
    /// </summary>
    public static PathGraph Load(NpgsqlConnection cx, NpgsqlTransaction? tx, string siteId)
    {
        var nodes = new List<GraphNode>();
        using (var cmd = new NpgsqlCommand(
            @"SELECT node_id, floor, x_m, y_m, z_m
                FROM loc.path_node
               WHERE site_id = @s
               ORDER BY node_id", cx, tx))
        {
            cmd.Parameters.AddWithValue("s", siteId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                nodes.Add(new GraphNode(
                    r.GetString(0), r.GetInt32(1), (double)r.GetDecimal(2),
                    (double)r.GetDecimal(3), (double)r.GetDecimal(4)));
        }

        var edges = new List<PathEdge>();
        using (var cmd = new NpgsqlCommand(
            @"SELECT from_node, to_node, kind, length_m, capacity_per_hour
                FROM loc.path_edge
               WHERE site_id = @s
               ORDER BY from_node, to_node", cx, tx))
        {
            cmd.Parameters.AddWithValue("s", siteId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                edges.Add(new PathEdge(
                    r.GetString(0), r.GetString(1), r.GetString(2),
                    (double)r.GetDecimal(3),
                    r.IsDBNull(4) ? null : (double)r.GetDecimal(4)));
        }

        return Build(nodes, edges);
    }

    /// <summary>One row of loc.path_node, in TRUE metres. Never px/py/pz.</summary>
    public sealed record GraphNode(string NodeId, int Floor, double X, double Y, double Z);

    /// <summary>
    /// Assembles the adjacency and the Dijkstra index from node and edge
    /// lists. Split out of <see cref="Load"/> so a graph can also be assembled
    /// from a MODIFIED list — which is how the sweep varies the number of VRC
    /// cars without touching the database or params/site-01.json.
    ///
    /// Node order is the caller's order and it is load-bearing: the Dijkstra
    /// result is an array indexed by that order, and with exact length ties
    /// between two lifts the relaxation order decides which one is chosen. Two
    /// graphs built from the same rows in the same order therefore route
    /// identically; every caller sorts ordinally, the way the query does.
    /// </summary>
    private static PathGraph Build(IReadOnlyList<GraphNode> nodes, IReadOnlyList<PathEdge> edges)
    {
        var g = new PathGraph();
        foreach (var n in nodes)
        {
            g._nodes[n.NodeId] = (n.Floor, n.X, n.Y, n.Z);
            g._adj[n.NodeId] = new List<PathEdge>();
            g._index[n.NodeId] = g._order.Count;
            g._order.Add(n.NodeId);
            g._nodeRows.Add(n);
        }
        foreach (var e in edges)
        {
            g._adj[e.FromNode].Add(e);
            // The reverse traversal carries the same kind, length and
            // capacity; only the direction of travel differs.
            g._adj[e.ToNode].Add(e with { FromNode = e.ToNode, ToNode = e.FromNode });
        }
        g.EdgeCount = edges.Count;
        g.AllEdges = edges;
        return g;
    }

    public bool HasNode(string nodeId) => _nodes.ContainsKey(nodeId);
    public int FloorOf(string nodeId) => _nodes[nodeId].Floor;
    public IReadOnlyList<GraphNode> Nodes => _nodeRows;

    /// <summary>
    /// How many physical VRC cars this graph has, derived from the node names
    /// the generator emits (F{floor}-VRC{n}) rather than from a parameter, so
    /// that a graph and its car count cannot disagree.
    /// </summary>
    public int VrcCars => _nodeRows
        .Where(n => n.NodeId.Contains("-VRC", StringComparison.Ordinal))
        .Select(n => n.NodeId[^1])
        .Distinct()
        .Count();

    /// <summary>
    /// The same building with a different number of VRC cars.
    ///
    /// THIS IS SYNTHESIS AND IT IS LABELLED AS SUCH EVERYWHERE IT IS REPORTED.
    /// The database describes a two-car building. "Would a third lift fix it?"
    /// cannot be answered by querying data that contains no third lift, so the
    /// sweep constructs one — and the only defensible way to construct one is
    /// to apply the generator's OWN placement rule instead of inventing a
    /// position:
    ///
    ///   * VRC{k} sits on aisle module k, 2.000 m outboard of the cross node
    ///     F{floor}-XS-A{k}, on every floor. Verified against loc.path_node:
    ///     VRC1 is at y = 2.800 beside F1-XS-A1, VRC2 at y = 8.400 beside
    ///     F1-XS-A2, both at x = -4.000 against the cross nodes' x = -2.000.
    ///   * A third car therefore lands at y = 14.000 beside F{floor}-XS-A3.
    ///     Its apron edge (2.000 m) and its lift edges (8.000 m at 34.04
    ///     pallets/hour) are COPIED from the existing cars, not chosen, so a
    ///     synthesised VRC is the same machine as the real two.
    ///
    /// Note what that rule implies, because it is not a thumb on the scale: a
    /// third car lands on F*-XS-A3, which is the cross node six of the eight
    /// dock doors already attach to, and which Step C identified as where the
    /// traffic actually is. The third lift helps as much as the results show
    /// it does BECAUSE of the generator's door clustering — so if the owner
    /// rules that clustering an artefact, the third-VRC numbers move with it.
    ///
    /// Capped at the number of aisle modules: a car has to hang off a cross
    /// node and there are three. A fourth throws rather than being sited in
    /// mid-air.
    /// </summary>
    public PathGraph WithVrcCars(int cars)
    {
        if (cars < 1) throw new ArgumentOutOfRangeException(nameof(cars), cars,
            "a building with no inter-floor transport is a different building, not a parameter value");
        var have = VrcCars;
        if (cars == have) return this;

        var nodes = _nodeRows.ToList();
        var edges = AllEdges.ToList();

        if (cars < have)
        {
            // Remove the HIGHEST-numbered cars. Dropping the lowest would
            // renumber the survivors and make per-car statistics from two
            // cells incomparable.
            var drop = new HashSet<string>(
                nodes.Where(n => n.NodeId.Contains("-VRC", StringComparison.Ordinal)
                                 && n.NodeId[^1] - '0' > cars)
                     .Select(n => n.NodeId), StringComparer.Ordinal);
            nodes.RemoveAll(n => drop.Contains(n.NodeId));
            edges.RemoveAll(e => drop.Contains(e.FromNode) || drop.Contains(e.ToNode));
        }
        else
        {
            var liftTemplate = edges.FirstOrDefault(TravelModel.IsLift)
                ?? throw new InvalidOperationException(
                    "no vrc_lift edge to copy; a synthesised car would need an invented capacity");
            var apronTemplate = edges.FirstOrDefault(e => e.Kind == "vrc_apron")
                ?? throw new InvalidOperationException(
                    "no vrc_apron edge to copy; a synthesised car would need an invented apron length");
            var carX = _nodes["F1-VRC1"].X;
            var floors = _nodeRows.Max(n => n.Floor);

            for (var k = have + 1; k <= cars; k++)
            {
                for (var f = 1; f <= floors; f++)
                {
                    var cross = $"F{f}-XS-A{k}";
                    if (!_nodes.TryGetValue(cross, out var xs))
                        throw new InvalidOperationException(
                            $"cannot place VRC{k}: there is no cross node {cross} to hang it off. " +
                            "The building has 3 aisle modules, so 3 cars is the most the generator's " +
                            "own placement rule can site. A fourth needs a building change, not a " +
                            "parameter change.");

                    var car = $"F{f}-VRC{k}";
                    nodes.Add(new GraphNode(car, f, carX, xs.Y, xs.Z));
                    edges.Add(apronTemplate with { FromNode = car, ToNode = cross });
                    if (f > 1)
                        edges.Add(liftTemplate with { FromNode = $"F{f - 1}-VRC{k}", ToNode = car });
                }
            }
        }

        // Re-sort into the ordinal order the queries read in, so a synthesised
        // graph routes by the same rule a loaded one does.
        nodes.Sort((a, b) => string.CompareOrdinal(a.NodeId, b.NodeId));
        edges.Sort((a, b) => string.CompareOrdinal(a.FromNode, b.FromNode) is var c && c != 0
            ? c : string.CompareOrdinal(a.ToNode, b.ToNode));
        return Build(nodes, edges);
    }

    /// <summary>
    /// The distinct physical car identifiers, taken from the vrc_lift edges'
    /// own endpoints and sorted, so "which cars exist" is read off the data
    /// rather than assumed to be '1' and '2'.
    /// </summary>
    public IReadOnlyList<char> LiftCars => AllEdges
        .Where(TravelModel.IsLift)
        .Select(e => e.FromNode[^1])
        .Distinct()
        .OrderBy(c => c)
        .ToList();

    /// <summary>
    /// The same building with every car's lift edges removed EXCEPT one.
    ///
    /// This is how a route FORCED THROUGH A NAMED CAR is obtained, and it is
    /// deliberately not done with the 1e-4 tie-break nudge in
    /// <see cref="Dijkstra"/>. That nudge can only ever break an exact tie — it
    /// is smaller than the 0.001 m resolution of length_m by design — so it
    /// cannot produce the route via the FARTHER car, which is exactly the route
    /// a selection rule must be able to cost before it can decide whether to
    /// take it. Deleting the other cars' lift edges makes the only way upstairs
    /// the car in question, so Dijkstra returns the genuine shortest path
    /// subject to "use this car", lateral detour included.
    ///
    /// Only the lift edges go. The other cars' nodes and apron edges remain, as
    /// dead ends, so the node order — which <see cref="Build"/> notes is
    /// load-bearing for tie resolution — is identical to the base graph's.
    /// </summary>
    public PathGraph WithOnlyCar(char car)
    {
        var edges = AllEdges.Where(e => !TravelModel.IsLift(e) || e.FromNode[^1] == car).ToList();
        if (!edges.Any(TravelModel.IsLift))
            throw new ArgumentException(
                $"no vrc_lift edge belongs to car '{car}'; a forced route through a car that " +
                "does not exist would silently become a same-floor route",
                nameof(car));
        return Build(_nodeRows, edges);
    }

    /// <summary>
    /// Shortest path by length_m, Dijkstra, cached per source.
    ///
    /// SHORTEST BY LENGTH IS NOT SHORTEST BY TIME, and the handoff specifies
    /// length. The lift edge is 8.000 m — cheap to a length metric — while
    /// costing 105.76 s of service, roughly as much as 232 m of aisle. A
    /// time-weighted router would detour a long way to avoid a lift. Routing
    /// on length therefore measures the building as a driver following signage
    /// would use it, not as an optimiser would, and the lift load this model
    /// reports is an upper bound on what a time-aware router would generate.
    /// </summary>
    public IReadOnlyList<PathEdge> ShortestPath(string from, string to, char preferCar = ' ')
    {
        if (!_nodes.ContainsKey(from)) throw new ArgumentException($"unknown node {from}", nameof(from));
        if (!_nodes.ContainsKey(to)) throw new ArgumentException($"unknown node {to}", nameof(to));

        var cacheKey = preferCar + from;
        if (!_cache.TryGetValue(cacheKey, out var fromSource))
        {
            fromSource = Dijkstra(from, preferCar);
            _cache[cacheKey] = fromSource;
        }
        if (!_index.TryGetValue(to, out var idx))
            throw new ArgumentException($"unknown node {to}", nameof(to));
        return fromSource[idx] ?? throw new InvalidOperationException(
            $"no path from {from} to {to}; the path graph is not connected, which is a data bug");
    }

    /// <summary>
    /// THE TIE-BREAK, and it is not a detail.
    ///
    /// Four of six representative dock-to-floor-2 routes are EXACTLY equal in
    /// length via VRC1 and via VRC2 — verified against the live edge table with
    /// a second, independent shortest-path implementation. The building is
    /// symmetric, so the two lifts are genuinely interchangeable for most
    /// traffic and the choice between them is made by whichever node the
    /// relaxation loop happened to reach first. That arbitrary choice decides
    /// which lift saturates, so a model that does not say what its tie-break is
    /// has a binding constraint chosen by its iteration order.
    ///
    /// <paramref name="preferCar"/> nudges one car's lift edges by 1e-4 m.
    /// Every length_m in loc.path_edge has three decimals, so the smallest
    /// genuine difference between two distinct path lengths is 0.001 m and a
    /// 1e-4 nudge can only ever break an exact tie — it can never turn a longer
    /// path into the chosen one. ' ' means no preference: first found wins,
    /// which is the behaviour a reader of "shortest path by length_m" would get
    /// by default and therefore the one reported as specified.
    /// </summary>
    private IReadOnlyList<PathEdge>[] Dijkstra(string source, char preferCar)
    {
        var dist = new Dictionary<string, double>(StringComparer.Ordinal);
        var prev = new Dictionary<string, PathEdge>(StringComparer.Ordinal);
        foreach (var n in _order) dist[n] = double.PositiveInfinity;
        dist[source] = 0;

        var pq = new PriorityQueue<string, double>();
        pq.Enqueue(source, 0);
        var done = new HashSet<string>(StringComparer.Ordinal);

        while (pq.TryDequeue(out var u, out var du))
        {
            if (!done.Add(u)) continue;
            if (du > dist[u]) continue;
            foreach (var e in _adj[u])
            {
                var cost = e.LengthM;
                if (preferCar != ' ' && e.Kind == "vrc_lift" && e.FromNode[^1] == preferCar)
                    cost -= 1e-4;
                var alt = du + cost;
                if (alt < dist[e.ToNode] - 1e-9)
                {
                    dist[e.ToNode] = alt;
                    prev[e.ToNode] = e;
                    pq.Enqueue(e.ToNode, alt);
                }
            }
        }

        var result = new IReadOnlyList<PathEdge>[_order.Count];
        for (var i = 0; i < _order.Count; i++)
        {
            var target = _order[i];
            if (target == source) { result[i] = Array.Empty<PathEdge>(); continue; }
            if (double.IsPositiveInfinity(dist[target])) { result[i] = null!; continue; }

            var walk = new List<PathEdge>();
            var cur = target;
            while (cur != source)
            {
                var e = prev[cur];
                walk.Add(e);
                cur = e.FromNode;
            }
            walk.Reverse();
            result[i] = walk;
        }
        return result;
    }
}

/// <summary>
/// slot_id -> path node.
///
/// A slot is a pallet position on a rack face; a path node is a point on the
/// travel aisle. They are different things and the schema keeps them in
/// different tables with no foreign key between them, so the join has to be
/// stated somewhere. It is stated HERE, as one query, and then VERIFIED: every
/// slot must map to a node that exists, or the load throws. A silently
/// unmapped slot would quietly drop trips out of the measurement and make
/// congestion look lower than it is.
///
/// The mapping rules follow the generator's naming, which is why it is
/// expressed in SQL over the slot's structural columns rather than by parsing
/// slot_id in C#: floor / aisle / bay are columns, so three of the four cases
/// need no string work at all. Staging is the exception — the lane number
/// lives only in the slot_id, because loc.slot.bay holds the pallet position
/// WITHIN the lane (STG-01-04 has bay = 4, not lane 4).
/// </summary>
public sealed class SlotNodeMap
{
    private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);

    public int Count => _map.Count;

    public string NodeFor(string slotId) => _map.TryGetValue(slotId, out var n)
        ? n
        : throw new KeyNotFoundException($"slot {slotId} has no path node");

    public static SlotNodeMap Load(NpgsqlConnection cx, NpgsqlTransaction? tx,
                                   string siteId, PathGraph graph)
    {
        var m = new SlotNodeMap();
        using var cmd = new NpgsqlCommand(
            @"SELECT s.slot_id,
                     CASE
                       WHEN s.zone_id IN ('DOCK','FACTORY') THEN s.slot_id
                       WHEN s.zone_id = 'STAGE' THEN 'STG-' || split_part(s.slot_id, '-', 2)
                       ELSE 'F' || s.floor || '-A' || s.aisle || '-B'
                            || lpad(s.bay::text, 3, '0')
                     END AS node_id
                FROM loc.slot s
               WHERE s.site_id = @s
               ORDER BY s.slot_id", cx, tx);
        cmd.Parameters.AddWithValue("s", siteId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var slot = r.GetString(0);
            var node = r.GetString(1);
            if (!graph.HasNode(node))
                throw new InvalidOperationException(
                    $"slot {slot} maps to path node {node}, which is not in loc.path_node. " +
                    "The slot-to-node rule and the generator's node naming have diverged; " +
                    "fix the rule rather than dropping the slot, or the congestion numbers " +
                    "are measured over fewer trips than actually happen.");
            m._map[slot] = node;
        }
        return m;
    }
}

/// <summary>
/// Turns a path into durations. One place, so that "how long does this take"
/// has exactly one answer in the codebase.
/// </summary>
public sealed class TravelModel
{
    private readonly SiteParams _p;

    public TravelModel(SiteParams p) => _p = p;

    /// <summary>
    /// How long a truck occupies one edge, excluding any wait to get on it.
    ///
    /// For a lift this is NOT length / speed. A VRC edge is 8.000 m — the
    /// floor-to-floor height — and 8.0 / 2.2 = 3.64 s is how long it would
    /// take a forklift to drive 8 m, which is not a thing that happens here.
    /// The VRC's own capacity row says 34.04 pallets/hour, so one cycle is
    /// 3600 / 34.04 = 105.76 s, and that cycle already contains load, travel
    /// and unload. Dividing the lift's length by a forklift speed would have
    /// understated the vertical move by 29x while looking like the same
    /// formula as every other edge.
    /// </summary>
    public double HoldSeconds(PathEdge e) =>
        e.Kind == "vrc_lift"
            ? 3600.0 / (e.CapacityPerHour ?? throw new InvalidOperationException(
                  $"vrc_lift edge {e.FromNode}->{e.ToNode} has NULL capacity_per_hour; " +
                  "the service time cannot be derived and must not be assumed"))
            : e.LengthM / _p.ForkliftSpeedMetresPerSecond;

    /// <summary>
    /// Exclusive = one truck per segment at a time.
    ///
    /// Scoped to kind='aisle' and nothing else, because the parameter's own
    /// basis names aisle_width_m (3.4 m, a single travel lane between rack
    /// faces) as the reason. cross_aisle is 4.0 m of cross aisle by the
    /// building block's footprint_x basis, the dock apron is 10.0 m, and the
    /// staging and VRC aprons are open floor. Extending exclusivity to those
    /// would be inventing a constraint the parameters do not state, and it is
    /// exactly the kind of invention that produces a congestion finding which
    /// is really a modelling artefact.
    /// </summary>
    public bool IsExclusiveAisle(PathEdge e) => _p.AisleSegmentExclusive && e.Kind == "aisle";

    public static bool IsLift(PathEdge e) => e.Kind == "vrc_lift";

    public double PickHandling => _p.PickHandlingSeconds;
    public double DropHandling => _p.DropHandlingSeconds;

    /// <summary>Unobstructed duration: handling plus every edge hold, with no queueing at all.</summary>
    public double FreeFlowSeconds(IReadOnlyList<PathEdge> path)
    {
        double t = _p.PickHandlingSeconds + _p.DropHandlingSeconds;
        foreach (var e in path) t += HoldSeconds(e);
        return t;
    }

    public static string F(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
}
