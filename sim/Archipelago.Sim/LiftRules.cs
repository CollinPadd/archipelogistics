namespace Archipelago.Sim;

// =========================================================================
// THE LIFT-SELECTION RULE.
//
// docs/phase1-findings.md, finding 2: 38% of lift-crossing traffic is an
// EXACT length tie between the two cars, so reassigning dock doors cannot
// resolve the imbalance on its own, and "the lever that moves the worst car
// most is the lift-selection rule, which is WMS task assignment, not the
// building."
//
// Routing before this file existed was shortest-path-by-length_m with a
// first-found tie-break, which hands every one of those ties to the same car
// because PathGraph.Dijkstra relaxes nodes in ordinal order. That is not a
// policy anybody chose; it is an iteration order. This file makes the policy
// explicit, pluggable and measurable.
//
// WHAT A RULE IS ALLOWED TO DO. A rule chooses, for one trip, which physical
// car that trip will use, from a set of precomputed candidate routes. It may
// not reorder a queue, pre-empt a job, hold a car, or change a length. That
// restriction is the whole point: everything in here has to be a decision a
// WMS could make when it releases a task, or the measurement is of something
// no warehouse could install.
//
// WHEN A RULE RUNS. Scheduler.StartTravelling, i.e. the instant a truck is in
// hand and the pallet has not moved. See the comment there.
// =========================================================================

/// <summary>
/// One trip's route if it uses one named car, with the costs a rule is
/// allowed to look at.
/// </summary>
/// <param name="Car">The physical car, as it appears in the F{floor}-VRC{n} node names.</param>
/// <param name="Path">Shortest path by length_m SUBJECT TO using this car.</param>
/// <param name="LengthM">Total metres, which is what "shortest path" means in this project.</param>
/// <param name="FreeFlowSeconds">Handling + travel + lift service, with no queueing at all.</param>
/// <param name="SecondsToReachCar">
/// Pick handling plus the drive from the origin to the moment of boarding the
/// car, excluding the car's own service time and excluding everything after
/// the lift. This is the "travel time to reach the car" term in rule 4 and it
/// is the only part of the trip a dispatcher could know before deciding.
/// </param>
public sealed record CarRoute(
    char Car,
    IReadOnlyList<PathEdge> Path,
    double LengthM,
    double FreeFlowSeconds,
    double SecondsToReachCar);

/// <summary>
/// Everything a rule needs about one trip, attached to the Job when the
/// workload is built, so that no rule ever runs a shortest-path search inside
/// the event loop. A WMS would hold the same thing as a routing table.
///
/// Null on a Job whose route never crosses a lift: there is no selection to
/// make, and making one anyway would mean counting same-floor trips in a
/// lift-balance statistic.
/// </summary>
/// <param name="OriginModule">
/// The aisle module (1, 2 or 3) the trip STARTS in — the dock door's cross
/// node for a putaway, the rack aisle for a pick. This is the "origin region"
/// static zoning assigns, and it is the only geographic fact any of these
/// rules is given.
/// </param>
/// <param name="Routes">One route per physical car, in car order.</param>
/// <param name="TiesExactly">
/// True when every candidate is the SAME LENGTH to within a millimetre — the
/// 38% of traffic the findings page identifies, where the choice of car costs
/// literally nothing in travel and is therefore free to be made on load.
/// A millimetre, because length_m carries three decimals, so 1e-3 is the
/// smallest difference the data can express and anything below it is float
/// noise rather than a shorter route.
/// </param>
public sealed record LiftChoice(
    int OriginModule,
    IReadOnlyList<CarRoute> Routes,
    bool TiesExactly)
{
    /// <summary>
    /// Builds the candidate set for one trip.
    ///
    /// <paramref name="perCar"/> holds one graph per car with every OTHER
    /// car's lift edges deleted (see PathGraph.WithOnlyCar), which is what
    /// makes a forced route through the farther car obtainable at all. The
    /// 1e-4 m tie-break nudge cannot do it: by construction it only ever
    /// breaks exact ties.
    ///
    /// Returns null when the unconstrained shortest path crosses no lift.
    /// </summary>
    public static LiftChoice? Build(
        string fromNode, string toNode, IReadOnlyList<PathEdge> basePath,
        IReadOnlyList<(char Car, PathGraph Graph)> perCar, TravelModel travel, int originModule)
    {
        if (!basePath.Any(TravelModel.IsLift)) return null;

        var routes = new List<CarRoute>(perCar.Count);
        foreach (var (car, g) in perCar)
        {
            var path = g.ShortestPath(fromNode, toNode);
            var toCar = travel.PickHandling;
            foreach (var e in path)
            {
                if (TravelModel.IsLift(e)) break;
                toCar += travel.HoldSeconds(e);
            }
            routes.Add(new CarRoute(car, path, path.Sum(e => e.LengthM),
                                    travel.FreeFlowSeconds(path), toCar));
        }

        var ties = routes.Max(r => r.LengthM) - routes.Min(r => r.LengthM) < 1e-3;
        return new LiftChoice(originModule, routes, ties);
    }

    /// <summary>The shortest candidate's length — the length the control rule drives.</summary>
    public double ShortestLengthM => Routes.Min(r => r.LengthM);
}

/// <summary>
/// A rule that picks a car for a trip at the moment the trip is dispatched.
/// </summary>
public interface ILiftRule
{
    /// <summary>Short machine-readable key; goes in the CSV.</summary>
    string Key { get; }

    string Name { get; }

    /// <summary>
    /// False when the decision is a pure function of the task and the layout,
    /// so a WMS could compute it when the task is CREATED and store it on the
    /// task. True when it depends on the state of the floor at dispatch time
    /// and therefore needs a live feed from the lift controller.
    ///
    /// This is the axis the whole comparison turns on: implementability, not
    /// optimality.
    /// </summary>
    bool IsDynamic { get; }

    /// <summary>What a real WMS would have to have for this to be installable.</summary>
    string Needs { get; }

    /// <summary>
    /// Sets <see cref="Job.Path"/> and <see cref="Job.FreeFlowSeconds"/> from
    /// one of <see cref="Job.Choice"/>'s candidates. Called only when there is
    /// more than one candidate.
    /// </summary>
    void Select(Job job, Scheduler scheduler);
}

/// <summary>
/// Shared machinery. Tie-breaks are resolved on <see cref="Job.Seq"/> parity
/// rather than on a counter held in the rule, deliberately: a counter would
/// make a rule's answer depend on the order jobs happened to be DISPATCHED in,
/// which varies with fleet size and with every other queue in the building, so
/// two runs of the same workload at two fleet sizes would differ for a reason
/// that is not the rule. Seq parity is a property of the task.
/// </summary>
internal static class RuleHelp
{
    public static CarRoute Alternate(Job job, IReadOnlyList<CarRoute> among) =>
        among[(int)(job.Seq % among.Count)];

    public static void Take(Job job, CarRoute route)
    {
        job.Path = route.Path;
        job.FreeFlowSeconds = route.FreeFlowSeconds;
    }
}

/// <summary>
/// RULE 1 — shortest path, first-found tie-break. THE CONTROL.
///
/// Select does nothing, and that is the correct implementation. The route on
/// the Job is already the output of PathGraph.ShortestPath with no car
/// preference: shortest by length_m, with ties resolved by whichever node the
/// relaxation loop reached first. Reimplementing that choice here would
/// produce a SECOND definition of the control which could drift from the
/// router's, and then the baseline every other rule is measured against would
/// be a reconstruction rather than the behaviour being replaced.
/// </summary>
public sealed class FirstFoundRule : ILiftRule
{
    public string Key => "first-found";
    public string Name => "shortest path, first-found tie-break (CONTROL — today's behaviour)";
    public bool IsDynamic => false;
    public string Needs => "nothing; it is what a shortest-path router does when nobody specifies a tie-break";
    public void Select(Job job, Scheduler scheduler) { /* the router already chose */ }
}

/// <summary>
/// RULE 2 — shortest path, balanced tie-break.
///
/// Strictly shorter wins; an EXACT tie alternates. This is the rule `travel`
/// has carried as its "BALANCED tie-break" scenario, and the findings page
/// already measured what it is worth on its own (VRC2 from 106.5% to 104.7%
/// in a single run). It is included because it is the cheapest possible
/// change — one line in a router — and because a comparison without it cannot
/// show how little a tie-break alone buys.
/// </summary>
public sealed class BalancedTieRule : ILiftRule
{
    public string Key => "balanced-tie";
    public string Name => "shortest path, balanced tie-break (exact ties split evenly)";
    public bool IsDynamic => false;
    public string Needs => "one line in the router; no new data and no runtime feed";

    public void Select(Job job, Scheduler scheduler)
    {
        var routes = job.Choice!.Routes;
        var best = routes.Min(r => r.LengthM);
        var tied = routes.Where(r => r.LengthM - best < 1e-3).ToList();
        RuleHelp.Take(job, tied.Count == 1 ? tied[0] : RuleHelp.Alternate(job, tied));
    }
}

/// <summary>
/// RULE 3 — least queue.
///
/// The car with fewer pallets ahead of it wins, measured at the instant of
/// dispatch, and length is not consulted at all. That is the rule as
/// specified and the omission is the finding to watch: it will send trips the
/// long way round, so total travel distance has to be reported beside the
/// wait, or this rule looks free when it is not.
///
/// Ties on depth — which is most of the time, because with a bounded fleet of
/// six trucks no lift queue can exceed five — fall back to the balanced
/// tie-break rather than to the shorter route, so that a tie on depth does not
/// quietly reintroduce the geometric bias the rule exists to remove.
/// </summary>
public sealed class LeastQueueRule : ILiftRule
{
    public string Key => "least-queue";
    public string Name => "least queue at the moment of the decision";
    public bool IsDynamic => true;
    public string Needs => "a live queue depth per car, i.e. a WCS/PLC feed the WMS polls at dispatch";

    public void Select(Job job, Scheduler scheduler)
    {
        var routes = job.Choice!.Routes;
        var best = int.MaxValue;
        foreach (var r in routes)
        {
            var d = scheduler.LiftDepth(r.Car);
            if (d < best) best = d;
        }
        var tied = routes.Where(r => scheduler.LiftDepth(r.Car) == best).ToList();
        RuleHelp.Take(job, tied.Count == 1 ? tied[0] : RuleHelp.Alternate(job, tied));
    }
}

/// <summary>
/// RULE 4 — least expected completion.
///
/// Score = queue depth x service time + travel time to reach the car, exactly
/// as specified, and the omission in that formula is deliberate and worth
/// naming: it does NOT include the travel AFTER the lift. A dispatcher
/// scoring "when will this pallet be upstairs" would be right to leave it
/// out; a dispatcher scoring "when will this truck be free again" would not.
/// The second is the better objective and it is not what the rule says, so it
/// is not what is implemented.
///
/// Service time comes off the candidate's own vrc_lift edge
/// (3600 / capacity_per_hour), never from a constant in this file. The day
/// the two cars stop sharing one capacity row, this rule scores them
/// correctly and nothing else has to change.
/// </summary>
public sealed class LeastExpectedCompletionRule : ILiftRule
{
    public string Key => "least-ecd";
    public string Name => "least expected completion (depth x service + travel to the car)";
    public bool IsDynamic => true;

    public string Needs =>
        "the live queue depth of rule 3, PLUS a per-car service-time estimate and a travel-time " +
        "engine able to cost origin-to-each-car at dispatch";

    private readonly TravelModel _travel;

    public LeastExpectedCompletionRule(TravelModel travel) => _travel = travel;

    public void Select(Job job, Scheduler scheduler)
    {
        var routes = job.Choice!.Routes;
        CarRoute? best = null;
        var bestScore = double.PositiveInfinity;
        foreach (var r in routes)
        {
            var lift = r.Path.First(TravelModel.IsLift);
            var score = scheduler.LiftDepth(r.Car) * _travel.HoldSeconds(lift) + r.SecondsToReachCar;
            // Strict improvement only, so an exact score tie keeps the first
            // car in car order and the rule stays deterministic.
            if (score < bestScore - 1e-9) { bestScore = score; best = r; }
        }
        RuleHelp.Take(job, best!);
    }
}

/// <summary>
/// RULE 5 — static zoning.
///
/// Each origin aisle module is assigned to one car, permanently, and every
/// trip starting in that module uses that car no matter what the geometry or
/// the queues say. Crude, and it is what a real WMS would actually do: it is a
/// column on a location master, it needs no runtime feed, it is auditable, and
/// an operator can be told what it is.
///
/// The map is supplied rather than computed in here. Choosing it is a planning
/// exercise over historical volume, which is what LiftRuleRun does on a
/// calibration seed and then holds fixed across every evaluation seed — a map
/// re-fitted per seed would be measuring a planner with tomorrow's volumes in
/// hand.
/// </summary>
public sealed class StaticZoningRule : ILiftRule
{
    private readonly IReadOnlyDictionary<int, char> _map;

    public StaticZoningRule(IReadOnlyDictionary<int, char> moduleToCar)
    {
        if (moduleToCar.Count == 0)
            throw new ArgumentException("an empty zoning map assigns nothing", nameof(moduleToCar));
        _map = moduleToCar;
    }

    public string Key => "static-zoning";

    public string Name => "static zoning: origin region -> car, permanently [" +
                          string.Join(" ", _map.OrderBy(kv => kv.Key)
                                               .Select(kv => $"A{kv.Key}->VRC{kv.Value}")) + "]";

    public bool IsDynamic => false;

    public string Needs =>
        "a zone-to-car column on the location master and nothing else: no live feed, no travel-time " +
        "engine, and the assignment is visible to an operator";

    public void Select(Job job, Scheduler scheduler)
    {
        var choice = job.Choice!;
        if (!_map.TryGetValue(choice.OriginModule, out var car))
            throw new InvalidOperationException(
                $"origin module {choice.OriginModule} is not in the zoning map. A zoning rule with a " +
                "hole in it silently falls back to whatever the router did, which would report the " +
                "control's behaviour under this rule's name.");

        var route = choice.Routes.FirstOrDefault(r => r.Car == car)
            ?? throw new InvalidOperationException(
                $"module A{choice.OriginModule} is zoned to VRC{car}, which has no candidate route " +
                "for this trip; the zoning map and the graph's cars disagree.");
        RuleHelp.Take(job, route);
    }
}

/// <summary>
/// The precomputed routing table every rule reads: one graph per car with the
/// other cars' lift edges deleted, plus the origin-region map static zoning
/// needs.
///
/// Built once per (graph, speed) and handed to the workload builder, because a
/// Dijkstra inside the event loop would make the rules' cost a property of the
/// measurement. A WMS holds the equivalent as a travel-time matrix.
/// </summary>
public sealed class LiftCandidates
{
    private readonly List<(char Car, PathGraph Graph)> _perCar = new();
    private readonly Dictionary<string, int> _module = new(StringComparer.Ordinal);
    private readonly TravelModel _travel;

    public IReadOnlyList<(char Car, PathGraph Graph)> PerCar => _perCar;
    public IReadOnlyList<char> Cars => _perCar.Select(p => p.Car).ToList();

    /// <summary>The aisle modules that actually originate traffic, ascending.</summary>
    public IReadOnlyList<int> Modules => _module.Values.Distinct().OrderBy(m => m).ToList();

    public LiftCandidates(PathGraph graph, TravelModel travel)
    {
        _travel = travel;
        foreach (var car in graph.LiftCars) _perCar.Add((car, graph.WithOnlyCar(car)));

        // Direct reading: the generator names every aisle, cross and rack node
        // with its module, e.g. F1-A2-B007 and F2-XS-A2.
        foreach (var n in graph.Nodes)
        {
            var i = n.NodeId.IndexOf("-A", StringComparison.Ordinal);
            if (i >= 0 && i + 2 < n.NodeId.Length && char.IsDigit(n.NodeId[i + 2]))
                _module[n.NodeId] = n.NodeId[i + 2] - '0';
        }

        // Dock doors and staging lanes carry no module in their names — which
        // is the whole door-clustering question — so each takes the module of
        // the cross node it physically attaches to. That is a fact about
        // loc.path_edge, not a naming convention, which is why it is read off
        // the edges.
        foreach (var e in graph.AllEdges)
        {
            if (e.Kind != "apron" && e.Kind != "staging_link") continue;
            if (_module.ContainsKey(e.FromNode) && !_module.ContainsKey(e.ToNode))
                _module[e.ToNode] = _module[e.FromNode];
            else if (_module.ContainsKey(e.ToNode) && !_module.ContainsKey(e.FromNode))
                _module[e.FromNode] = _module[e.ToNode];
        }
    }

    /// <summary>
    /// The origin region of a node. Throws rather than defaulting: a node with
    /// no region would be silently unzoned, and an unzoned origin under rule 5
    /// is an origin that keeps the control's routing while being counted as
    /// zoned.
    /// </summary>
    public int ModuleOf(string nodeId) => _module.TryGetValue(nodeId, out var m)
        ? m
        : throw new KeyNotFoundException(
            $"path node {nodeId} has no aisle module, so no origin region can be assigned to it");

    public LiftChoice? For(string fromNode, string toNode, IReadOnlyList<PathEdge> basePath) =>
        LiftChoice.Build(fromNode, toNode, basePath, _perCar, _travel, ModuleOf(fromNode));
}
