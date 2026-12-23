namespace Archipelago.Sim;

/// <summary>
/// A single-server FIFO resource: a lift car, or one aisle segment.
///
/// Both are the same shape — capacity one, first come first served — and the
/// only difference is how long a holder keeps it, which the caller supplies.
/// One type for both is what makes "do the lifts or the aisles bind first" a
/// comparison between two numbers produced by identical arithmetic rather than
/// two numbers produced by two code paths that might not agree about what a
/// wait is.
///
/// The queue is a real queue, not a formula. An M/M/1 expression would hand
/// back a mean and nothing else; this hands back every individual wait, which
/// is what the handoff asks to be recorded, and it is the only way to see a
/// tail.
/// </summary>
public sealed class FifoServer
{
    private readonly Queue<Job> _waiting = new();

    public FifoServer(string key, string kind) { Key = key; Kind = kind; }

    public string Key { get; }
    public string Kind { get; }
    public bool Busy { get; private set; }

    public int Grants { get; private set; }
    public int Blocked { get; private set; }
    public double TotalWaitSeconds { get; private set; }
    public double MaxWaitSeconds { get; private set; }
    public double TotalBusySeconds { get; private set; }
    public int MaxQueueLength { get; private set; }

    /// <summary>
    /// Takes the resource if it is free. If not, parks the job at the back of
    /// the queue and returns false; the job is resumed by <see cref="Release"/>.
    /// </summary>
    public bool TryAcquire(Job job, double now)
    {
        if (!Busy)
        {
            Busy = true;
            Grants++;
            return true;
        }
        job.BlockedSince = now;
        _waiting.Enqueue(job);
        Blocked++;
        if (_waiting.Count > MaxQueueLength) MaxQueueLength = _waiting.Count;
        return false;
    }

    /// <summary>
    /// Frees the resource and hands it to the longest-waiting job, which is
    /// RETURNED rather than resumed here. A release happens inside another
    /// job's event handler, and re-entering the scheduler from there would
    /// give the run an ordering that depends on call depth.
    /// </summary>
    public Job? Release(double now, double heldFor)
    {
        TotalBusySeconds += heldFor;
        if (_waiting.Count == 0) { Busy = false; return null; }

        var next = _waiting.Dequeue();
        var wait = now - next.BlockedSince;
        TotalWaitSeconds += wait;
        if (wait > MaxWaitSeconds) MaxWaitSeconds = wait;
        next.RecordWait(Kind, wait);
        Grants++;
        return next;   // stays Busy: ownership transferred, not released
    }

    public double MeanWaitPerGrant => Grants == 0 ? 0 : TotalWaitSeconds / Grants;

    /// <summary>
    /// Jobs parked on this server right now, excluding the one in service.
    ///
    /// EXPOSED FOR THE LIFT-SELECTION RULES and for nothing else. The
    /// least-queue and least-expected-completion rules are defined as
    /// decisions made "at the moment of the decision", so they need the depth
    /// at that instant rather than any statistic over the run — and
    /// MaxQueueLength, the only queue number this class published before, is a
    /// high-water mark and would make every decision identical after the first
    /// busy minute.
    /// </summary>
    public int WaitingCount => _waiting.Count;

    /// <summary>Waiting jobs plus the one in service: how many pallets are ahead of a newcomer.</summary>
    public int Depth => _waiting.Count + (Busy ? 1 : 0);

    /// <summary>Fraction of the run this resource was occupied. The utilisation number.</summary>
    public double Utilisation(double horizonSeconds)
        => horizonSeconds <= 0 ? 0 : TotalBusySeconds / horizonSeconds;
}

/// <summary>
/// The forklift fleet: N interchangeable trucks and one shared FIFO queue.
///
/// This is NOT part of what Step C asks for, and it is here deliberately.
/// Without a bounded fleet every pallet starts moving the instant it appears,
/// so the model measures aisle contention in a building with infinitely many
/// forklifts. That is a real upper bound on aisle congestion and a useless
/// estimate of lift congestion, because the lift queue would be fed by more
/// trucks than exist. material_handling.forklift_count is in the parameters,
/// so the bound costs no invented number; size 0 turns it off and the run
/// reports both so the effect of the choice is visible rather than baked in.
///
/// Modelling assumption, stated because it is not in the parameters: a trip is
/// ONE task and the truck stays with the pallet, including while the pallet is
/// on the VRC. If the real operation hands off at the lift — truck A drops on
/// the car, truck B collects upstairs — then lift wait does not consume fleet
/// time and the fleet is less loaded than this reports. There is no parameter
/// that says which it is.
/// </summary>
public sealed class TruckPool
{
    private readonly bool[] _busy;
    private readonly Queue<Job> _waiting = new();

    public TruckPool(int size) => _busy = new bool[size];

    public int Size => _busy.Length;
    public int Grants { get; private set; }
    public int Blocked { get; private set; }
    public double TotalWaitSeconds { get; private set; }
    public double MaxWaitSeconds { get; private set; }
    public double TotalBusySeconds { get; private set; }
    public int MaxQueueLength { get; private set; }
    public int PeakInUse { get; private set; }

    public double MeanWaitPerGrant => Grants == 0 ? 0 : TotalWaitSeconds / Grants;
    public double Utilisation(double horizonSeconds)
        => Size == 0 || horizonSeconds <= 0 ? 0 : TotalBusySeconds / (Size * horizonSeconds);

    /// <summary>Index of an acquired truck, or -1 if the job was parked.</summary>
    public int TryAcquire(Job job, double now)
    {
        if (Size == 0) return -1;   // unbounded fleet: caller treats -1 as "no truck needed"
        for (var i = 0; i < _busy.Length; i++)
        {
            if (_busy[i]) continue;
            _busy[i] = true;
            Grants++;
            var inUse = InUse();
            if (inUse > PeakInUse) PeakInUse = inUse;
            return i;
        }
        job.BlockedSince = now;
        _waiting.Enqueue(job);
        Blocked++;
        if (_waiting.Count > MaxQueueLength) MaxQueueLength = _waiting.Count;
        return -1;
    }

    /// <summary>Returns a truck and hands it to the next waiter, if any.</summary>
    public Job? Release(int truck, double now, double heldFor)
    {
        TotalBusySeconds += heldFor;
        if (_waiting.Count == 0) { _busy[truck] = false; return null; }

        var next = _waiting.Dequeue();
        var wait = now - next.BlockedSince;
        TotalWaitSeconds += wait;
        if (wait > MaxWaitSeconds) MaxWaitSeconds = wait;
        next.RecordWait("truck", wait);
        Grants++;
        next.Truck = truck;          // ownership transferred; _busy[truck] stays true
        return next;
    }

    private int InUse()
    {
        var n = 0;
        foreach (var b in _busy) if (b) n++;
        return n;
    }
}

/// <summary>
/// One pallet move, from one slot to another, as a resumable state machine.
///
/// A state machine rather than async/await because determinism matters more
/// than elegance: the run seed is a parameter, so two runs of the same seed
/// must produce the same waits, which means the order in which blocked jobs
/// resume has to be decided by the scheduler and never by the thread pool.
/// </summary>
public sealed class Job
{
    public enum Stage { AtDock, ReleasingDock, NeedTruck, Travelling, ReleasingEdge, Dropping, Done }

    public required long Seq { get; init; }
    public required string TaskType { get; init; }     // 'putaway' | 'pick'
    public required string RefType { get; init; }      // 'inbound' | 'outbound'
    public required string? RefKey { get; init; }
    public required string FromSlot { get; init; }
    public required string ToSlot { get; init; }
    public required string ItemNumber { get; init; }
    /// <summary>
    /// The route this trip will actually drive.
    ///
    /// SETTABLE as of the lift-selection work, and only a <see cref="LiftChoice"/>
    /// plus an <see cref="ILiftRule"/> ever writes it — at dispatch, before a
    /// single metre has been travelled. It was init-only while every route was
    /// decided when the workload was built, which is exactly the assumption a
    /// dynamic selection rule exists to remove: least-queue cannot be decided
    /// at task-creation time because the queue it reads does not exist yet.
    /// With no rule attached, nothing writes it and the path is the one the
    /// workload builder put there, which is why `travel` and `sweep` are
    /// unchanged.
    /// </summary>
    public required IReadOnlyList<PathEdge> Path { get; set; }
    public required double ArrivedAt { get; init; }
    /// <summary>Settable for the same reason <see cref="Path"/> is: it is a function of the path.</summary>
    public required double FreeFlowSeconds { get; set; }

    /// <summary>
    /// The dock door this pallet came off a trailer at, or null for a trip
    /// that does not start at a door (every pick).
    ///
    /// ADDED for Step E. Nullable with a default rather than `required` so
    /// that every existing construction site of Job keeps compiling: the dock
    /// queue is an addition to the Step C model, not a change to it, and a run
    /// that does not enable the dock behaves exactly as Step C's did.
    /// </summary>
    public string? DockDoorSlot { get; init; }

    /// <summary>
    /// The per-car routes this trip could take, or null when the trip does not
    /// cross a lift and there is therefore no lift to select.
    ///
    /// Nullable with a default, like DockDoorSlot: a workload built without
    /// candidates is the Step C workload and behaves exactly as it did.
    /// </summary>
    public LiftChoice? Choice { get; init; }

    /// <summary>
    /// The car this trip was assigned, stamped at dispatch for EVERY rule
    /// including the control, or ' ' for a trip that never leaves its floor.
    ///
    /// This is the measurement that makes offered load comparable across rules.
    /// Counting traversals from the servers would count COMPLETIONS, and a
    /// saturated car completes exactly its capacity no matter how much work was
    /// pointed at it — the distinction the sweep's instability detector is built
    /// on. Stamping the assignment instead records what the rule DECIDED.
    /// </summary>
    public char ChosenCar { get; set; } = ' ';

    public Stage Phase { get; set; } = Stage.NeedTruck;
    public int EdgeIndex { get; set; }
    public double BlockedSince { get; set; }
    public double StartedAt { get; set; }
    public double FinishedAt { get; set; }

    /// <summary>Index into the fleet, or -1 when the fleet bound is off.</summary>
    public int Truck { get; set; } = -1;

    public FifoServer? Held { get; set; }
    public double HeldSince { get; set; }

    // The breakdown. wrk.work_q has ONE duration column and these are four
    // different things; see the note in TravelRun about what the schema can
    // and cannot carry.
    public double TruckWait { get; private set; }
    public double AisleWait { get; private set; }
    public double LiftWait { get; private set; }
    public double DockWait { get; private set; }
    public double LiftService { get; private set; }
    public int LiftEdges { get; private set; }
    public int AisleEdges { get; private set; }

    public void RecordWait(string kind, double seconds)
    {
        switch (kind)
        {
            case "truck": TruckWait += seconds; break;
            case "aisle": AisleWait += seconds; break;
            case "lift": LiftWait += seconds; break;
            case "dock": DockWait += seconds; break;
            default: throw new ArgumentOutOfRangeException(nameof(kind), kind, "unknown wait kind");
        }
    }

    public void CountLift(double service) { LiftEdges++; LiftService += service; }
    public void CountAisle() => AisleEdges++;

    // ----------------------------------------------------------- trace
    //
    // ADDED for the site drill-down export. OPT-IN AND PURELY ADDITIVE: the
    // list is null unless a caller creates one, nothing in the scheduler
    // reads it back, and no branch is taken on it other than the null-
    // conditional Add. A traced run and an untraced run therefore produce
    // identical numbers, which is the only basis on which instrumenting a
    // model whose figures are already published is allowed at all.
    //
    // WHY IT EXISTS. FinishedAt - StartedAt is one total over four different
    // durations (travel, handling, aisle wait, lift wait + service), and a
    // renderer handed only the total has to invent a distribution of the
    // waits along the route in order to place the truck. This records where
    // the time actually went, so the drill-down interpolates between real
    // waypoints at real instants instead of apportioning a total.
    public List<EdgePass>? Trace { get; set; }

    /// <summary>
    /// One segment of one trip: the instant the truck entered the edge and
    /// the instant it left. A GAP between one pass's Exit and the next pass's
    /// Enter is the truck standing still in a queue, which is exactly what the
    /// drill-down has to draw and what an apportioned total cannot show.
    /// </summary>
    public readonly record struct EdgePass(
        int EdgeIndex, string FromNode, string ToNode, string Kind,
        double EnterSeconds, double ExitSeconds, bool Queued);

    /// <summary>Pallet appears to pallet lands — includes waiting for a truck.</summary>
    public double CycleSeconds => FinishedAt - ArrivedAt;

    /// <summary>Wheels-moving duration, excluding the wait for a truck to become free.</summary>
    public double TaskSeconds => FinishedAt - StartedAt;

    public double TotalWait => TruckWait + AisleWait + LiftWait + DockWait;

    /// <summary>
    /// A fresh, unrun copy of this job's immutable description.
    ///
    /// Job carries mutable scheduler state, so handing the same instance to
    /// two scenarios would start the second from the first's end state. Both
    /// the Step C scenario loop and the Step E sweep need that copy, and two
    /// hand-written field-by-field copies is one place for a new field to be
    /// forgotten — which would silently drop it from one run and not the
    /// other. One method, so adding a field to Job cannot diverge the copies.
    /// </summary>
    public Job CloneFresh() => new()
    {
        Seq = Seq,
        TaskType = TaskType,
        RefType = RefType,
        RefKey = RefKey,
        FromSlot = FromSlot,
        ToSlot = ToSlot,
        ItemNumber = ItemNumber,
        Path = Path,
        ArrivedAt = ArrivedAt,
        FreeFlowSeconds = FreeFlowSeconds,
        DockDoorSlot = DockDoorSlot,
        Choice = Choice,
    };
}

/// <summary>
/// The scheduler. One event queue, one clock, no threads.
///
/// Time only ever moves forward and only ever to the next scheduled event, so
/// two trucks that contend for a segment contend at the instants they really
/// arrive. The short alternative — walk each trip end to end reserving
/// resources as you go — silently produces a world in which a trip stuck
/// behind a lift still holds its place in every aisle queue ahead of it. That
/// world's congestion numbers are not wrong by a little.
/// </summary>
public sealed class Scheduler
{
    private readonly PriorityQueue<Job, (double Time, long Seq)> _events = new();
    private readonly Dictionary<string, FifoServer> _servers = new(StringComparer.Ordinal);
    private readonly TravelModel _travel;
    private readonly bool _liftPerCar;
    private long _tie;

    /// <param name="fleetSize">
    /// Trucks in the fleet; 0 removes the bound. See <see cref="TruckPool"/>.
    /// </param>
    /// <param name="liftPerCar">
    /// Collapses the four vrc_lift edges onto two servers, one per physical
    /// VRC. Four independent servers is what the handoff specifies and what
    /// loc.path_edge describes, but it lets VRC1 carry a pallet from floor 1
    /// to 2 and another from 2 to 3 in the same instant, which one car cannot
    /// do. Both are run; the difference is a finding, not a setting.
    /// </param>
    /// <param name="dockServiceSeconds">
    /// Seconds of door occupancy per inbound pallet, or 0 to leave the dock
    /// unmodelled, which is exactly what Step C did.
    ///
    /// DEFAULTS TO 0 SO STEP C'S NUMBERS DO NOT MOVE. The dock has never been
    /// a queue in this model — it has only ever been the arithmetic ceiling
    /// "8 doors x 18/door-hour = 144/hour" — and switching it on by default
    /// would silently change every number Step C published. The sweep turns it
    /// on and says so; `travel` leaves it off and stays comparable.
    /// </param>
    /// <param name="rule">
    /// The lift-selection rule, or null for the behaviour every run before it
    /// had: whatever route the workload builder chose is the route driven.
    /// Null is the default so `travel` and `sweep` are untouched.
    /// </param>
    public Scheduler(TravelModel travel, int fleetSize, bool liftPerCar,
                     double dockServiceSeconds = 0, ILiftRule? rule = null)
    {
        _travel = travel;
        _liftPerCar = liftPerCar;
        _dockServiceSeconds = dockServiceSeconds;
        _rule = rule;
        Fleet = new TruckPool(fleetSize);
        if (rule is not null && !liftPerCar)
            throw new ArgumentException(
                "a lift-selection rule chooses between physical CARS, so the lift servers have to " +
                "be per car. With one server per vrc_lift edge the rule would be selecting between " +
                "two halves of the same hoist.", nameof(rule));
    }

    private readonly ILiftRule? _rule;

    /// <summary>
    /// How many pallets are ahead of a newcomer at one car, right now.
    ///
    /// The rules read this and nothing else about the server, so a rule cannot
    /// reach into the queue and reorder it. Returns 0 for a car that has not
    /// been touched yet — a server is created on first use, and "no server" and
    /// "an idle server" are the same thing to a job arriving at it.
    /// </summary>
    public int LiftDepth(char car) =>
        _servers.TryGetValue("VRC" + car, out var s) ? s.Depth : 0;

    private readonly double _dockServiceSeconds;

    public TruckPool Fleet { get; }
    public IReadOnlyCollection<FifoServer> Servers => _servers.Values;
    public double Now { get; private set; }
    public List<Job> Completed { get; } = new();

    /// <summary>Per-pallet door occupancy in force for this run; 0 = dock not modelled.</summary>
    public double DockServiceSeconds => _dockServiceSeconds;

    public void Submit(Job job)
    {
        // A pallet that came off a trailer starts AT THE DOOR, not at the
        // forklift queue. Deciding that here rather than in Job's initialiser
        // keeps "is the dock modelled in this run?" a property of the run and
        // not of the workload, so one workload can be handed to a dock-aware
        // and a dock-blind scenario and the difference attributed.
        if (_dockServiceSeconds > 0 && job.DockDoorSlot is not null)
            job.Phase = Job.Stage.AtDock;
        Schedule(job, job.ArrivedAt);
    }

    private void Schedule(Job job, double at) => _events.Enqueue(job, (at, _tie++));

    private FifoServer ServerFor(PathEdge e)
    {
        // Node names are F{floor}-VRC{n}, so the physical car is the last
        // character of either endpoint.
        var key = TravelModel.IsLift(e) && _liftPerCar
            ? "VRC" + e.FromNode[^1]
            : e.SegmentKey;
        var kind = TravelModel.IsLift(e) ? "lift" : "aisle";
        if (!_servers.TryGetValue(key, out var s))
        {
            s = new FifoServer(key, kind);
            _servers[key] = s;
        }
        return s;
    }

    /// <summary>
    /// One FIFO server per dock door. Keyed on the door's own slot id, so the
    /// eight doors are eight independent queues — which is the whole point:
    /// "144 pallets/hour" is the sum of eight ceilings, and a sum does not say
    /// whether the traffic is spread over eight doors or piled onto one.
    /// </summary>
    private FifoServer DockServerFor(string doorSlot)
    {
        var key = "DOOR:" + doorSlot;
        if (!_servers.TryGetValue(key, out var s))
        {
            s = new FifoServer(key, "dock");
            _servers[key] = s;
        }
        return s;
    }

    public void Run()
    {
        while (_events.TryDequeue(out var job, out var at))
        {
            Now = at.Time;
            Advance(job);
        }
    }

    /// <summary>
    /// Advances one job as far as it goes without time passing, then either
    /// schedules its resume or leaves it parked on a resource queue.
    /// </summary>
    private void Advance(Job job)
    {
        while (true)
        {
            switch (job.Phase)
            {
                // ---------------------------------------------------- dock
                // THE DOCK AS A QUEUE, NOT A CEILING.
                //
                // Step C's model had no dock at all: a pallet appeared at a
                // door slot and waited only for a forklift, so the declared
                // 18 pallets/door-hour could never bind no matter how much
                // arrived. That is why "the dock binds below 12.8
                // pallets/door-hour" has been an arithmetic claim for weeks
                // and never a measurement.
                //
                // The door is held per pallet and released before the truck is
                // asked for, because the pallet has to be off the trailer and
                // on the apron before anything can collect it. See
                // SiteParams.DockServiceSeconds for why this OVERCHARGES, and
                // in which direction that makes the conclusion safe.
                case Job.Stage.AtDock:
                {
                    var door = DockServerFor(job.DockDoorSlot!);
                    if (!door.TryAcquire(job, Now)) return;   // parked on the door queue
                    BeginDockHold(job, door);
                    return;
                }

                case Job.Stage.ReleasingDock:
                {
                    var door = job.Held ?? throw new InvalidOperationException(
                        "releasing a dock door that was never held");
                    job.Held = null;
                    var next = door.Release(Now, Now - job.HeldSince);
                    if (next is not null) BeginDockHold(next, door);
                    job.Phase = Job.Stage.NeedTruck;
                    continue;   // no time passes between clearing the door and wanting a truck
                }

                case Job.Stage.NeedTruck:
                {
                    if (Fleet.Size > 0)
                    {
                        var truck = Fleet.TryAcquire(job, Now);
                        if (truck < 0) return;   // parked on the fleet queue
                        job.Truck = truck;
                    }
                    StartTravelling(job);
                    return;
                }

                case Job.Stage.Travelling:
                {
                    if (job.EdgeIndex >= job.Path.Count)
                    {
                        job.Phase = Job.Stage.Dropping;
                        Schedule(job, Now + _travel.DropHandling);
                        return;
                    }
                    var e = job.Path[job.EdgeIndex];
                    var hold = _travel.HoldSeconds(e);
                    if (!TravelModel.IsLift(e) && !_travel.IsExclusiveAisle(e))
                    {
                        // Open floor: cross aisle, dock apron, staging or VRC
                        // apron. Traversed, not queued for.
                        job.Trace?.Add(new Job.EdgePass(
                            job.EdgeIndex, e.FromNode, e.ToNode, e.Kind,
                            Now, Now + hold, Queued: false));
                        job.EdgeIndex++;
                        Schedule(job, Now + hold);
                        return;
                    }
                    var server = ServerFor(e);
                    if (!server.TryAcquire(job, Now)) return;   // parked; resumed by Release
                    BeginHold(job, server, e, hold);
                    return;
                }

                case Job.Stage.ReleasingEdge:
                {
                    var server = job.Held ?? throw new InvalidOperationException(
                        "releasing an edge that was never held");
                    job.Held = null;
                    var next = server.Release(Now, Now - job.HeldSince);
                    if (next is not null)
                    {
                        var e = next.Path[next.EdgeIndex];
                        BeginHold(next, server, e, _travel.HoldSeconds(e));
                    }
                    job.EdgeIndex++;
                    job.Phase = Job.Stage.Travelling;
                    continue;   // no time passes between letting go and asking for the next segment
                }

                case Job.Stage.Dropping:
                {
                    job.FinishedAt = Now;
                    job.Phase = Job.Stage.Done;
                    Completed.Add(job);
                    if (Fleet.Size > 0)
                    {
                        var handedTo = Fleet.Release(job.Truck, Now, Now - job.StartedAt);
                        job.Truck = -1;
                        if (handedTo is not null)
                        {
                            StartTravelling(handedTo);
                        }
                    }
                    return;
                }

                case Job.Stage.Done:
                    return;

                default:
                    throw new InvalidOperationException("unreachable job stage");
            }
        }
    }

    /// <summary>
    /// The truck is in hand: stamp the start and burn the pick handling time.
    /// Handling happens at the origin slot, off the travel aisle, so it holds
    /// no segment while it happens.
    /// </summary>
    private void StartTravelling(Job job)
    {
        // THE MOMENT OF THE DECISION.
        //
        // A truck is in hand and the pallet has not moved. This is where a WMS
        // assigns the task, so it is where the selection rule runs: any earlier
        // and a "live queue depth" rule would be reading a queue from before the
        // trip was even released; any later and the truck would already be
        // committed to a lateral direction.
        //
        // The car is stamped whether or not a rule ran, so the control rule's
        // assignment is recorded by the same code path as every other rule's.
        if (_rule is not null && job.Choice is { Routes.Count: > 1 })
            _rule.Select(job, this);
        var liftEdge = job.Path.FirstOrDefault(TravelModel.IsLift);
        job.ChosenCar = liftEdge is null ? ' ' : liftEdge.FromNode[^1];

        job.StartedAt = Now;
        job.Phase = Job.Stage.Travelling;
        Schedule(job, Now + _travel.PickHandling);
    }

    /// <summary>
    /// Occupies one dock door for one pallet's worth of unload time.
    /// </summary>
    private void BeginDockHold(Job job, FifoServer door)
    {
        job.Held = door;
        job.HeldSince = Now;
        job.Phase = Job.Stage.ReleasingDock;
        Schedule(job, Now + _dockServiceSeconds);
    }

    private void BeginHold(Job job, FifoServer server, PathEdge e, double hold)
    {
        job.Held = server;
        job.HeldSince = Now;
        job.Trace?.Add(new Job.EdgePass(
            job.EdgeIndex, e.FromNode, e.ToNode, e.Kind,
            Now, Now + hold, Queued: true));
        if (TravelModel.IsLift(e)) job.CountLift(hold); else job.CountAisle();
        job.Phase = Job.Stage.ReleasingEdge;
        Schedule(job, Now + hold);
    }
}
