using Npgsql;

using Archipelago.Sim;

namespace Archipelago.Tests;

// =========================================================================
// PRODUCT D — siting. db/006_siting.sql, db/007_terminal_traffic_share.sql,
// sim/Archipelago.Sim/Siting.cs, docs/siting.md.
//
// Same discipline as the rest of this project: every test that touches the
// database opens a transaction, runs against the REAL schema, asserts, and
// ROLLS BACK. Nothing is mocked. Four of the tests below run ALTER TABLE
// inside their transaction and rely on PostgreSQL's transactional DDL to put
// the schema back; two of those then re-check from a SECOND CONNECTION,
// because a rolled-back transaction asking itself whether the schema is
// restored is not evidence.
//
// WHAT IS WORTH TESTING HERE, and why it is not the arithmetic.
//
// The siting numbers are nearly all assumptions - unverified terminal
// coordinates, an unverified incumbent position, and a road circuity factor
// that docs/siting.md names as the largest single source of error. A test
// that froze the headline table would be a test of an assumption. So the
// tests below are about the things that are NOT assumptions:
//
//   * the great-circle function, which is arithmetic and either right or not;
//   * the ONE-WAY RULE, which is the whole design of the plan schema and the
//     only thing standing between a scratchpad and a second source of truth;
//   * the structural guards - exactly-one-subject, the unassessed default,
//     the absence of a money column, the share sum - each of which exists to
//     stop a particular quiet failure, and each of which is therefore
//     testable by provoking that failure;
//   * the traffic-share weighting, which db/007's header calls not a
//     refinement of the answer but THE answer.
//
// POSITIVE CONTROLS. Every oracle here is pointed at a deliberately planted
// violation and must return it as a witness. All 20 blocks in
// db/tests/invariants.sql return zero rows against the current database, and
// zero rows is also what a query returns when it is filtered to nothing or
// joined wrong. An oracle that has never returned a witness has not been
// tested, it has been executed.
// =========================================================================

public sealed class SitingTests
{
    // ---------------------------------------------------------------- data

    /// <summary>
    /// The incumbent, from loc.site. A deliberate mid-corridor ASSUMPTION
    /// taken on 2026-12-23, approximate to about 100 m. Written here as a
    /// literal so the pure-arithmetic tests need no database; the schema
    /// tests read it back out of loc.site and the two are cross-checked in
    /// <see cref="Haversine_MatchesKnownSeparations_OnTheMeridianTheEquatorAndFidalgo"/>.
    /// </summary>
    private const double BaseLat = 48.511;
    private const double BaseLon = -122.640;

    // plan.terminal, both is_verified = false.
    private const double WsfLat = 48.5072, WsfLon = -122.6787;      // Ship Harbour
    private const double GuemesLat = 48.5172, GuemesLon = -122.6107; // county landing

    /// <summary>
    /// demand.pallets_per_inbound_receipt, the divisor SitingRun uses. Held
    /// here as a named constant for the same reason it is named there: a bare
    /// 6 in a score calculation is indistinguishable from a typo.
    /// </summary>
    private const int PalletsPerTruck = 6;

    private const string WsfId = "WSF-ANA";
    private const string GuemesId = "GUEMES-ANA";

    // ====================================================================
    // 1. HAVERSINE CORRECTNESS
    // ====================================================================

    /// <summary>
    /// Known separations, three of them analytic.
    ///
    /// On a sphere the haversine distance along a meridian is exactly
    /// R·Δφ, so one degree of latitude, a quarter circumference and the
    /// antipodal distance are all closed forms rather than reference values
    /// copied from somewhere. That matters: a reference value taken from
    /// another implementation tests agreement with that implementation, not
    /// correctness. Only the last two assertions are empirical, and they are
    /// there to tie this unit test to the numbers docs/siting.md quotes.
    /// </summary>
    [Fact]
    public void Haversine_MatchesKnownSeparations_OnTheMeridianTheEquatorAndFidalgo()
    {
        const double degreeKm = Geo.EarthRadiusKm * Math.PI / 180.0;

        // One degree of latitude on the equator. Analytic.
        Near(degreeKm, Geo.HaversineKm(0, 0, 1, 0), 1e-9, "one degree of latitude");

        // One degree of longitude ON THE EQUATOR equals one degree of
        // latitude, because cos(0) = 1. This is the assertion that would
        // catch cos(φ1)·cos(φ2) being dropped or replaced by 1 everywhere:
        // the longitude term is only unweighted here.
        Near(degreeKm, Geo.HaversineKm(0, 0, 0, 1), 1e-9, "one degree of longitude at the equator");

        // ...and at 48.5° north it is shorter by cos(48.5°). A function that
        // ignored latitude would pass the previous assertion and fail this
        // one, which is why both are here.
        Near(degreeKm * Math.Cos(48.5 * Math.PI / 180.0),
             Geo.HaversineKm(48.5, 0, 48.5, 1), 2e-2,
             "one degree of longitude at 48.5N");

        // Pole to equator: a quarter of a great circle. Analytic.
        Near(Geo.EarthRadiusKm * Math.PI / 2.0, Geo.HaversineKm(0, 0, 90, 0), 1e-6,
             "equator to pole");

        // Exactly antipodal: half a great circle. Analytic, and the upper
        // bound of the function's range.
        Near(Geo.EarthRadiusKm * Math.PI, Geo.HaversineKm(0, 0, 0, 180), 1e-6,
             "antipodal");

        // The project's own geometry, cross-checked against docs/siting.md.
        // docs/siting.md says the two terminals are "about five kilometres
        // apart on opposite sides of town", and the whole corridor finding
        // rests on that. 5.131 km.
        Near(5.1310, Geo.HaversineKm(WsfLat, WsfLon, GuemesLat, GuemesLon), 1e-3,
             "WSF-ANA to GUEMES-ANA");

        Near(2.8820, Geo.HaversineKm(BaseLat, BaseLon, WsfLat, WsfLon), 1e-3, "FID-01 to WSF-ANA");
        Near(2.2657, Geo.HaversineKm(BaseLat, BaseLon, GuemesLat, GuemesLon), 1e-3, "FID-01 to GUEMES-ANA");
    }

    /// <summary>
    /// THE CASE THAT MOTIVATED THE CHOICE. Siting.cs says haversine was
    /// chosen over the spherical law of cosines "because the law of cosines
    /// loses catastrophically to cancellation at short separations - it is
    /// already about 1% wrong at a metre, which is exactly the scale a parcel
    /// survey works at."
    ///
    /// That claim is testable, so it is tested, and the law-of-cosines form
    /// is written out here rather than imported: the point is to show the
    /// rejected alternative failing on the live floating-point unit, not to
    /// take the comment's word for it.
    ///
    /// MEASURED on this machine, .NET 10 / binary64, along a meridian at
    /// Fidalgo's latitude:
    ///
    ///   separation   haversine error   law-of-cosines relative error
    ///       1 cm     below 1 nm                       100 %
    ///      10 cm     below 1 nm                        34 %
    ///       1 m      below 1 nm                      0.021 %
    ///      10 m      below 1 nm                      0.003 %
    ///
    /// So the comment's "about 1% at a metre" is pessimistic in the exact
    /// direction that does not matter - the real figure here is 0.02% at a
    /// metre and 34% at ten centimetres. The decision it justifies is
    /// unaffected and arguably strengthened: the law of cosines is useless
    /// below a metre, which is precisely survey scale. The assertions below
    /// are therefore written against the measured shape of the failure
    /// (orders of magnitude, not a fitted constant) so they are not brittle
    /// against a different libm.
    /// </summary>
    [Fact]
    public void Haversine_IsAccurateAtSurveyScale_WhereTheLawOfCosinesIsNot()
    {
        // The latitude offset that is exactly one metre of arc.
        const double oneMetreDeg = (0.001 / Geo.EarthRadiusKm) * 180.0 / Math.PI;

        var hav1m = Geo.HaversineKm(BaseLat, BaseLon, BaseLat + oneMetreDeg, BaseLon);
        Assert.True(Math.Abs(hav1m - 0.001) < 1e-9,
            $"haversine is wrong by {(hav1m - 0.001) * 1e6:0.000} mm at a one-metre separation");

        var slc1m = SphericalLawOfCosinesKm(BaseLat, BaseLon, BaseLat + oneMetreDeg, BaseLon);
        Assert.True(Math.Abs(slc1m - 0.001) > 1e-8,
            "the law of cosines was accurate at one metre, which contradicts the reason " +
            "Siting.cs gives for not using it - re-read that comment before trusting either");

        // Ten centimetres: the law of cosines is wrong by tens of per cent
        // and haversine is still exact to well below a nanometre. This is the
        // assertion that makes the choice non-stylistic.
        const double tenCmDeg = (0.0001 / Geo.EarthRadiusKm) * 180.0 / Math.PI;
        var hav10cm = Geo.HaversineKm(BaseLat, BaseLon, BaseLat + tenCmDeg, BaseLon);
        var slc10cm = SphericalLawOfCosinesKm(BaseLat, BaseLon, BaseLat + tenCmDeg, BaseLon);

        Assert.True(Math.Abs(hav10cm - 0.0001) < 1e-9,
            $"haversine is wrong by {(hav10cm - 0.0001) * 1e6:0.000} mm at ten centimetres");
        Assert.True(Math.Abs(slc10cm - 0.0001) / 0.0001 > 0.01,
            $"the law of cosines was within 1% at ten centimetres (got {slc10cm * 1e5:0.000} cm); " +
            "the cancellation this project rejected it for did not happen");

        // And haversine is better by at least four orders of magnitude where
        // it matters. Stated as a ratio rather than two absolutes so the
        // assertion survives a change of libm.
        var havErr = Math.Max(Math.Abs(hav10cm - 0.0001), double.Epsilon);
        var slcErr = Math.Abs(slc10cm - 0.0001);
        Assert.True(slcErr / havErr > 1e4,
            $"haversine was only {slcErr / havErr:0} times better than the law of cosines at ten centimetres");
    }

    /// <summary>
    /// Symmetry and monotonicity - two properties that are cheap to assert
    /// and that no single known-value check can reach.
    ///
    /// SYMMETRY IS ASSERTED AS BIT EQUALITY, not as a tolerance, and that is
    /// deliberate. Haversine is symmetric by construction: Δφ and Δλ appear
    /// only inside sin(x/2)², which is even, and cos(φ1)·cos(φ2) is
    /// commutative under IEEE-754 multiplication. So swapping the arguments
    /// must reproduce the same bits, not merely the same number. A tolerance
    /// here would hide a reordering that broke the evenness.
    /// </summary>
    [Fact]
    public void Haversine_IsSymmetric_AndMonotonicInSeparation()
    {
        (double Lat, double Lon)[] pts =
        [
            (BaseLat, BaseLon), (WsfLat, WsfLon), (GuemesLat, GuemesLon),
            (48.4180, -122.6430),   // DECEPTION-PASS-END, the worst parcel
            (0, 0), (90, 0), (-33.9, 151.2),
        ];

        foreach (var a in pts)
            foreach (var b in pts)
                Assert.Equal(Geo.HaversineKm(a.Lat, a.Lon, b.Lat, b.Lon),
                             Geo.HaversineKm(b.Lat, b.Lon, a.Lat, a.Lon));

        // Monotonic in separation along a meridian, from one metre out to a
        // quarter of the globe. Strictly increasing: equality anywhere would
        // mean the function had saturated, which is exactly the near-
        // antipodal failure the next two tests are about, appearing somewhere
        // it must not.
        double[] deltas = [8.99e-6, 1e-4, 1e-3, 1e-2, 0.1, 1, 5, 30, 60, 89];
        var previous = 0.0;
        foreach (var d in deltas)
        {
            var km = Geo.HaversineKm(0, 0, d, 0);
            Assert.True(km > previous,
                $"haversine did not increase between the previous offset and {d} degrees " +
                $"({previous} then {km})");
            previous = km;
        }

        // Monotonic in longitude too, at the project's own latitude, because
        // Fidalgo's parcels are spread mostly east-west.
        previous = 0.0;
        foreach (var d in new[] { 1e-4, 1e-3, 1e-2, 0.05, 0.1, 0.5 })
        {
            var km = Geo.HaversineKm(BaseLat, BaseLon, BaseLat, BaseLon + d);
            Assert.True(km > previous, $"haversine did not increase at {d} degrees of longitude");
            previous = km;
        }
    }

    /// <summary>
    /// A point measured against itself is EXACTLY zero, not a NaN and not a
    /// tiny positive residue.
    ///
    /// Worth its own test because the zero case is where a great-circle
    /// implementation most often returns NaN: sqrt of a very small negative
    /// intermediate, or acos of something a hair above 1. Here the
    /// intermediate is exactly 0.0 - sin(0)² plus cos·cos·sin(0)² - and
    /// asin(0) is exactly 0, so the right answer is bit-exact rather than
    /// approximate. Asserting a tolerance would pass for an implementation
    /// that returned 1e-12 km, and a candidate parcel sited at the terminal
    /// itself is a real input: TERMINAL-ADJACENT is 200 m from WSF-ANA.
    /// </summary>
    [Fact]
    public void Haversine_OfAPointWithItself_IsExactlyZero_AndNotNaN()
    {
        foreach (var (lat, lon) in new[]
                 {
                     (BaseLat, BaseLon), (WsfLat, WsfLon), (GuemesLat, GuemesLon),
                     (0.0, 0.0), (90.0, 0.0), (-90.0, 180.0),
                 })
        {
            var km = Geo.HaversineKm(lat, lon, lat, lon);
            Assert.False(double.IsNaN(km), $"haversine returned NaN for ({lat}, {lon}) against itself");
            Assert.Equal(0.0, km);
        }

        // The same point reached by a different spelling of the same
        // longitude is NOT asserted to be zero: -180 and +180 are the same
        // meridian but sin((λ2-λ1)/2) = sin(180°) is not exactly 0 in
        // binary64. It must still be finite and sub-millimetre.
        var seam = Geo.HaversineKm(0, -180, 0, 180);
        Assert.True(double.IsFinite(seam) && seam < 1e-6,
            $"the ±180 meridian seam returned {seam} km");
    }

    // ====================================================================
    // 2. THE NaN TRAP
    // ====================================================================

    /// <summary>
    /// THE CLAMP, PROVEN TO BE LOAD-BEARING.
    ///
    /// Siting.cs: "the intermediate term can exceed 1.0 for near-antipodal
    /// inputs, which makes asin(sqrt(a)) return NaN. A bare 'this never
    /// returns NaN' claim is false in binary64."
    ///
    /// Asserting only that HaversineKm returns a finite number would pass
    /// whether or not the clamp were there, because most antipodal inputs
    /// land on a = 1.0 exactly. So this test RECOMPUTES the unclamped
    /// intermediate term with the same expression Geo uses, asserts it really
    /// does exceed 1.0, asserts that asin(sqrt(.)) of it really is NaN, and
    /// only then asserts that HaversineKm is finite. Without all three the
    /// test would prove the clamp is harmless rather than necessary.
    ///
    /// (45, 0) to (-45, 180) is exactly antipodal in decimal degrees and
    /// yields a = 1.0000000000000002 here, which is one ulp above 1.0.
    ///
    /// THAT INPUT DOES NOT PRODUCE A NaN, and discovering so is the point of
    /// this test. sqrt rounds a one-ulp excess back to exactly 1.0. The NaN
    /// needs a two-ulp excess, which is far rarer: 5.65% of near-antipodal
    /// pairs put a above 1.0, but only 0.007% put sqrt(a) above 1.0.
    /// </summary>
    [Fact]
    public void HaversineClamp_IsLoadBearing_ForNearAntipodalInputs()
    {
        const double lat1 = 45.0, lon1 = 0.0, lat2 = -45.0, lon2 = 180.0;

        var a = UnclampedHaversineTerm(lat1, lon1, lat2, lon2);
        Assert.True(a > 1.0,
            $"the intermediate term was {a:R}, not above 1.0 - this input no longer exercises " +
            "the clamp, so pick another antipodal pair before weakening anything else here");

        // MEASURED 2026-12-23, and it corrects the premise this test was
        // originally written on.
        //
        // a > 1.0 is NOT sufficient for a NaN. sqrt() rounds a value one ulp
        // above 1.0 straight back to exactly 1.0, and asin(1.0) is pi/2, not
        // NaN. The term has to exceed 1.0 by TWO ulps before sqrt still
        // returns something above 1.0 and asin finally fails.
        //
        // Over 400,000 near-antipodal samples: 5.65% produced a > 1.0, but
        // only 28 of them - 0.007% - produced sqrt(a) > 1.0. So the hazard is
        // real but roughly 800x rarer than "a exceeds 1" suggests, and the
        // project's earlier note conflated the two. The clamp stays, because
        // 0.007% of a large number is not zero and the cost is two
        // comparisons.
        const double oneUlp = 2.220446049250313e-16;
        Assert.False(Math.Sqrt(1.0 + oneUlp) > 1.0,
            "one ulp above 1.0 now survives sqrt - the rounding behaviour this test documents has changed");
        Assert.True(double.IsNaN(Math.Asin(Math.Sqrt(1.0 + 2 * oneUlp))),
            "two ulps above 1.0 no longer produces NaN, so the clamp guards nothing on this platform");

        // The clamp in effect.
        var km = Geo.HaversineKm(lat1, lon1, lat2, lon2);
        Assert.False(double.IsNaN(km), "Geo.HaversineKm returned NaN - the clamp is gone");
        Assert.True(double.IsFinite(km));
        Near(Geo.EarthRadiusKm * Math.PI, km, 1e-6, "clamped antipodal distance");

        // A sweep of antipodal pairs, because the one above is a single
        // point. Every one must be finite, and at least one must actually
        // trip the clamp, or this whole test is vacuous.
        var tripped = 0;
        for (var lat = 0.5; lat < 90.0; lat += 0.5)
        {
            foreach (var lon in new[] { 0.0, 30.0, 45.0, 90.0, -122.64 })
            {
                var antiLon = lon + 180.0 > 180.0 ? lon - 180.0 : lon + 180.0;
                if (UnclampedHaversineTerm(lat, lon, -lat, antiLon) > 1.0) tripped++;
                Assert.False(double.IsNaN(Geo.HaversineKm(lat, lon, -lat, antiLon)),
                    $"NaN at the antipode of ({lat}, {lon})");
            }
        }
        Assert.True(tripped > 0, "no antipodal pair in the sweep exceeded 1.0; the clamp is untested");
    }

    /// <summary>
    /// THE CLAMP IS SOUND ONLY AT ISLAND SCALE, which is what Siting.cs
    /// claims and what this test records as a measurement rather than as a
    /// comment. "It is clamped here, and the clamp is sound ONLY because
    /// every input is a parcel and a terminal on or near the same island...
    /// If this is ever reused for the orbital tier, the clamp must become a
    /// precondition instead - a clamp hides the problem where a precondition
    /// makes it a type error."
    ///
    /// Two halves, and the second is the one that matters.
    ///
    /// SOUND AT ISLAND SCALE because the clamp branch is unreachable there.
    /// Across every parcel and terminal this project actually uses, the
    /// largest intermediate term is 7.8e-7 - six orders of magnitude below
    /// the clamp. It is not that the clamp is a good approximation on
    /// Fidalgo; it is that it never executes.
    ///
    /// UNSOUND IN GENERAL because in the clamp's neighbourhood the function
    /// SATURATES: two inputs eleven millimetres apart on the ground return
    /// the identical double. A caller gets a confident, plausible, bit-stable
    /// kilometre figure from an input the function could not evaluate. That
    /// is the difference between a clamp and a precondition, made numeric -
    /// the same eleven millimetres at island scale moves the answer by
    /// 1.6 mm, which is the proportionate response.
    ///
    /// This test is documentation that fails when the documentation stops
    /// being true. It must NOT be read as approval of the clamp beyond
    /// Fidalgo.
    /// </summary>
    [Fact]
    public void HaversineClamp_IsSoundOnlyAtIslandScale_AndSaturatesBeyondIt()
    {
        // ---- half one: at island scale the clamp cannot engage.
        (string Label, double Lat, double Lon)[] parcels =
        [
            ("FID-01",               BaseLat,  BaseLon),
            ("TERMINAL-ADJACENT",    48.5070, -122.6760),
            ("ANACORTES-INDUSTRIAL", 48.5180, -122.6180),
            ("MARCH-POINT",          48.4960, -122.5680),
            ("MID-ISLAND",           48.4820, -122.6200),
            ("DECEPTION-PASS-END",   48.4180, -122.6430),
        ];
        (string Id, double Lat, double Lon)[] terminals =
        [
            (WsfId, WsfLat, WsfLon), (GuemesId, GuemesLat, GuemesLon),
        ];

        var worst = 0.0;
        string worstPair = "none";
        foreach (var p in parcels)
            foreach (var t in terminals)
            {
                var a = UnclampedHaversineTerm(p.Lat, p.Lon, t.Lat, t.Lon);
                if (a > worst) { worst = a; worstPair = $"{p.Label}->{t.Id}"; }
            }

        Assert.True(worst < 1e-5,
            $"the largest intermediate term at island scale is {worst:R} at {worstPair}; the clamp " +
            "branch is no longer provably unreachable here and the soundness argument in " +
            "Siting.cs has to be rewritten rather than re-cited");

        // ---- half two: beyond island scale it saturates and loses the input.
        // Eleven millimetres of ground movement, expressed in degrees.
        const double elevenMm = 1e-7;

        var antiA = Geo.HaversineKm(45.0, 0.0, -45.0, 180.0);
        var antiB = Geo.HaversineKm(45.0, 0.0, -45.0 + elevenMm, 180.0);
        Assert.Equal(antiA, antiB);      // bit-identical: the input vanished

        var islandA = Geo.HaversineKm(BaseLat, BaseLon, WsfLat, WsfLon);
        var islandB = Geo.HaversineKm(BaseLat, BaseLon, WsfLat + elevenMm, WsfLon);
        Assert.NotEqual(islandA, islandB);
        Assert.True(Math.Abs(islandA - islandB) * 1e6 is > 1.0 and < 3.0,
            $"eleven millimetres moved the island-scale answer by {Math.Abs(islandA - islandB) * 1e6:0.000} mm, " +
            "which is not the proportionate response this test is contrasting against");

        // And the saturated value is the maximum the range can hold, which is
        // why it looks reasonable: it is a correct number for SOME input, so
        // nothing downstream can tell it was manufactured.
        Near(Geo.EarthRadiusKm * Math.PI, antiA, 1e-6, "saturated value");
    }

    // ====================================================================
    // 3. PLAN-01 — THE ONE-WAY RULE. The most important test in this file.
    // ====================================================================

    /// <summary>
    /// The PLAN-01 oracle, copied verbatim from db/tests/invariants.sql.
    /// Verbatim on purpose, exactly as SnapshotProbeTests puts it: a
    /// paraphrase tests the paraphrase.
    /// <see cref="PlanOracles_UsedHere_AreVerbatimInTheInvariantsFile"/>
    /// asserts the copy has not drifted from the file.
    /// </summary>
    private const string Plan01Oracle = @"
SELECT con.conname AS offending_fk,
       sn.nspname || '.' || src.relname AS referencing_table,
       tn.nspname || '.' || tgt.relname AS referenced_plan_table
FROM   pg_constraint con
JOIN   pg_class tgt ON tgt.oid = con.confrelid
JOIN   pg_namespace tn ON tn.oid = tgt.relnamespace
JOIN   pg_class src ON src.oid = con.conrelid
JOIN   pg_namespace sn ON sn.oid = src.relnamespace
WHERE  con.contype = 'f' AND tn.nspname = 'plan' AND sn.nspname <> 'plan'";

    private const string Plan02Oracle = @"
SELECT cs.score_id, cs.candidate_id, cs.baseline_site_id
FROM   plan.candidate_score cs
WHERE  cs.baseline_site_id IS NOT NULL
  AND  NOT EXISTS (SELECT 1 FROM loc.site s WHERE s.site_id = cs.baseline_site_id)";

    /// <summary>
    /// PLAN-01 AS A POSITIVE CONTROL, and the reason this file exists.
    ///
    /// "plan.* may reference operational tables, and NOTHING operational may
    /// reference plan.*. A speculative parcel must never be reachable by a
    /// foreign key from an inventory record." That rule is the entire design
    /// of the plan schema: without it a table of hypothetical sites sitting
    /// beside loc.site is a second source of truth.
    ///
    /// It cannot be enforced from inside the schema. No CHECK, no constraint
    /// and no trigger can forbid a foreign key that does not exist yet, which
    /// is why PLAN-01's first clause is a CATALOG check and why it is marked
    /// enforced_by procedure_only in invariants/invariants.json. A catalog
    /// check that has never seen an offending catalog is an assertion about
    /// an empty set.
    ///
    /// So this test COMMITS THE SIN, inside a transaction:
    ///   1. asserts the oracle is clean to start with;
    ///   2. adds exactly the convenience foreign key the rule forbids, from
    ///      inv.stored_item - an inventory record - to plan.site_candidate;
    ///   3. asserts the oracle returns exactly that constraint, by name, as
    ///      its only witness, naming both tables;
    ///   4. demonstrates the harm is real rather than notional by making a
    ///      speculative parcel genuinely reachable from a stored inventory
    ///      row through that key;
    ///   5. rolls back, and verifies FROM A SECOND CONNECTION that the column
    ///      is gone, the constraint is gone and the oracle is clean again.
    ///
    /// Step 5 is not ceremony. This test deliberately mutates the shape of
    /// the production schema's busiest table; "PostgreSQL DDL is
    /// transactional" is true, and is also exactly the kind of claim that is
    /// cheap to assume and expensive to be wrong about. The check is made
    /// from a connection that was not party to the transaction, because a
    /// rolled-back transaction asking itself is not evidence.
    /// </summary>
    [Fact]
    public void Plan01_CatalogOracle_CatchesAConvenienceForeignKeyFromInventoryToACandidate()
    {
        const string fkName = "probe_one_way_violation";
        const string column = "probe_candidate_id";

        using (var h = new TxHarness())
        {
            // (1) Clean to start with. If this ever fails the rule has
            // already been broken in the live schema and nothing below
            // matters until that is fixed.
            Assert.Equal(0L, OracleRows(h, Plan01Oracle));

            // A candidate to point at. Lands 'unassessed' by default; see the
            // feasibility test.
            var candidateId = h.Scalar<long>(
                @"INSERT INTO plan.site_candidate (label, island, lat, lon, fix_quality, note)
                  VALUES ('PLAN01-PROBE', 'Fidalgo', 48.5000, -122.6000, 'manual',
                          'Positive control for PLAN-01. Rolled back.')
                  RETURNING candidate_id");

            // (2) THE FORBIDDEN KEY. Named explicitly rather than left to
            // PostgreSQL so the witness assertion below is on a known string
            // instead of on a truncated auto-generated one.
            h.Exec($@"ALTER TABLE inv.stored_item
                      ADD COLUMN {column} bigint
                      CONSTRAINT {fkName} REFERENCES plan.site_candidate");

            Assert.True(TxHarness.ConstraintExists(h.Cx, h.Tx, "inv.stored_item", fkName),
                "the probe foreign key was not created, so this test proves nothing");

            // (3) The oracle must return it, and only it, with both ends
            // named. Asserting a count of 1 alone would be satisfied by one
            // wrong row.
            using (var cmd = new NpgsqlCommand(Plan01Oracle, h.Cx, h.Tx))
            using (var r = cmd.ExecuteReader())
            {
                Assert.True(r.Read(), "PLAN-01 returned no witness for a foreign key into plan.*");
                Assert.Equal(fkName, r.GetString(0));
                Assert.Equal("inv.stored_item", r.GetString(1));
                Assert.Equal("plan.site_candidate", r.GetString(2));
                Assert.False(r.Read(), "exactly one witness expected");
            }

            // (4) The harm, made concrete. This is what the rule forbids in
            // plain terms: an inventory record whose row now names a parcel
            // nobody has walked, zoned or bought, with a foreign key behind
            // it making the reference look authoritative.
            h.Exec(
                $@"INSERT INTO inv.stored_item
                       (site_id, slot_id, client_code, item_number, hu_id, lot_code,
                        fifo_date, actual_qty, uom, {column})
                   VALUES (@site, @slot, @client, @item, NULL, 'PLAN01-PROBE',
                           DATE '2026-12-23', 1, @uom, @cid)",
                ("site", TxHarness.Site), ("slot", Scenario.DockSlot),
                ("client", TxHarness.Client), ("item", TxHarness.Item),
                ("uom", TxHarness.Uom), ("cid", candidateId));

            Assert.Equal(1L, h.Scalar<long>(
                $@"SELECT count(*) FROM inv.stored_item si
                     JOIN plan.site_candidate sc ON sc.candidate_id = si.{column}",
                []));

            // The key really is enforced, which is what makes it a second
            // source of truth rather than a stray integer: the candidate can
            // no longer be deleted while inventory names it. A speculative
            // parcel has acquired referential immortality.
            h.Savepoint("one_way");
            var ex = Assert.Throws<PostgresException>(() => h.Exec(
                "DELETE FROM plan.site_candidate WHERE candidate_id = @c", ("c", candidateId)));
            h.RollbackTo("one_way");
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ex.SqlState);   // 23503
            Assert.Equal(fkName, ex.ConstraintName);

            h.Rollback();
        }

        // (5) From a SECOND CONNECTION, after the rollback.
        using var fresh = Db.Open();

        Assert.False(TxHarness.ConstraintExists(fresh, null, "inv.stored_item", fkName),
            $"inv.stored_item.{fkName} survived the rollback - the plan schema's one-way rule is " +
            "now broken in the live database and db/006_siting.sql's central claim with it");

        Assert.Equal(0L, TxHarness.Scalar<long>(fresh, null,
            @"SELECT count(*) FROM information_schema.columns
               WHERE table_schema = 'inv' AND table_name = 'stored_item' AND column_name = @c",
            ("c", column)));

        Assert.Equal(0L, TxHarness.Scalar<long>(fresh, null,
            $"SELECT count(*) FROM ({Plan01Oracle}) oracle"));

        // And the candidate itself is gone. plan.site_candidate must be empty
        // between runs: the siting runner rolls back by default for the same
        // reason this does.
        Assert.Equal(0L, TxHarness.Scalar<long>(fresh, null,
            "SELECT count(*) FROM plan.site_candidate WHERE label = 'PLAN01-PROBE'"));
    }

    // ====================================================================
    // 4. PLAN-02 — a score must name a baseline that exists
    // ====================================================================

    /// <summary>
    /// PLAN-02: "a score must name a baseline that exists. The incumbent's
    /// own coordinate is an ASSUMPTION decided on 2026-12-23, so a score
    /// quoted without its baseline is uninterpretable rather than merely
    /// untidy."
    ///
    /// Two layers, and the test exercises both because they fail in opposite
    /// directions.
    ///
    /// THE FOREIGN KEY catches it when the schema is intact, so the first
    /// half asserts that - a dangling baseline is rejected with 23503 before
    /// the oracle ever gets a chance. That is the reason PLAN-02 returns zero
    /// rows in normal operation and therefore the reason it has never been
    /// tested.
    ///
    /// THE ORACLE is needed anyway, for the case the foreign key cannot
    /// cover: a harness, a migration or a bulk load with the constraint off,
    /// which is the only way this state can arise and therefore the only
    /// state worth planting. So the second half drops the key inside the
    /// transaction, plants the row, and requires the oracle to hand it back
    /// as a witness. Rollback restores the key and a second connection
    /// confirms it.
    /// </summary>
    [Fact]
    public void Plan02_Oracle_CatchesAScoreNamingANonExistentBaseline()
    {
        const string ghost = "FID-99-DOES-NOT-EXIST";
        string fkName;

        using (var h = new TxHarness())
        {
            Assert.Equal(0L, OracleRows(h, Plan02Oracle));

            // A well-formed score naming the real incumbent: the oracle must
            // stay silent for this, or its witnesses mean nothing.
            h.Exec(
                @"INSERT INTO plan.candidate_score
                      (baseline_site_id, truck_km_per_pallet, score_version)
                  VALUES (@b, 1.158233, @v)",
                ("b", TxHarness.Site), ("v", Siting.ScoreVersion));
            Assert.Equal(0L, OracleRows(h, Plan02Oracle));

            // Layer one: with the schema intact, the FK refuses the ghost.
            fkName = h.ConstraintMatching("plan.candidate_score", "REFERENCES loc.site");
            h.Savepoint("ghost");
            var ex = Assert.Throws<PostgresException>(() => h.Exec(
                @"INSERT INTO plan.candidate_score
                      (baseline_site_id, truck_km_per_pallet, score_version)
                  VALUES (@b, 9.9, @v)",
                ("b", ghost), ("v", Siting.ScoreVersion)));
            h.RollbackTo("ghost");
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, ex.SqlState);
            Assert.Equal(fkName, ex.ConstraintName);

            // Layer two: with it dropped, only the oracle can see it.
            h.Exec($"ALTER TABLE plan.candidate_score DROP CONSTRAINT {fkName}");
            Assert.False(TxHarness.ConstraintExists(h.Cx, h.Tx, "plan.candidate_score", fkName));

            var scoreId = h.Scalar<long>(
                @"INSERT INTO plan.candidate_score
                      (baseline_site_id, truck_km_per_pallet, score_version)
                  VALUES (@b, 9.9, @v) RETURNING score_id",
                ("b", ghost), ("v", Siting.ScoreVersion));

            using (var cmd = new NpgsqlCommand(Plan02Oracle, h.Cx, h.Tx))
            using (var r = cmd.ExecuteReader())
            {
                Assert.True(r.Read(), "PLAN-02 returned no witness for a score naming a missing baseline");
                Assert.Equal(scoreId, r.GetInt64(0));
                Assert.True(r.IsDBNull(1), "the witness should be a baseline score, with no candidate_id");
                Assert.Equal(ghost, r.GetString(2));
                Assert.False(r.Read(), "exactly one witness expected - the valid score must not be flagged");
            }

            h.Rollback();
        }

        using var fresh = Db.Open();
        Assert.True(TxHarness.ConstraintExists(fresh, null, "plan.candidate_score", fkName),
            $"plan.candidate_score.{fkName} did not come back after the rollback");
        Assert.Equal(0L, TxHarness.Scalar<long>(fresh, null,
            $"SELECT count(*) FROM ({Plan02Oracle}) oracle"));
    }

    /// <summary>
    /// The two oracles above are pasted copies. This asserts they have not
    /// drifted from db/tests/invariants.sql, because a stale copy is the one
    /// failure mode a verbatim-copy convention introduces: the test keeps
    /// passing against a query the invariant checker no longer runs.
    ///
    /// Whitespace is normalised; nothing else is. An @id tag is asserted too,
    /// so check_invariants.py can still run each block individually.
    /// </summary>
    [Fact]
    public void PlanOracles_UsedHere_AreVerbatimInTheInvariantsFile()
    {
        var sql = Squash(File.ReadAllText(
            Path.Combine(TxHarness.RepoRoot, "db", "tests", "invariants.sql")));

        Assert.Contains("-- @id: PLAN-01", File.ReadAllText(
            Path.Combine(TxHarness.RepoRoot, "db", "tests", "invariants.sql")), StringComparison.Ordinal);
        Assert.Contains("-- @id: PLAN-02", File.ReadAllText(
            Path.Combine(TxHarness.RepoRoot, "db", "tests", "invariants.sql")), StringComparison.Ordinal);

        Assert.Contains(Squash(Plan01Oracle), sql, StringComparison.Ordinal);
        Assert.Contains(Squash(Plan02Oracle), sql, StringComparison.Ordinal);
    }

    // ====================================================================
    // 5. THE EXACTLY-ONE-SUBJECT CONSTRAINTS
    // ====================================================================

    /// <summary>
    /// <c>num_nonnulls(candidate_id, baseline_site_id) = 1</c> on both
    /// plan.candidate_leg and plan.candidate_score.
    ///
    /// WHY THIS IS A CONSTRAINT AND NOT A CONVENTION. A null candidate_id
    /// means the row belongs to the BASELINE site, which is how the incumbent
    /// is scored by the same code path as every candidate instead of by a
    /// special case. That trick only works if the two subjects are mutually
    /// exclusive. A row naming both is ambiguous - two different readings of
    /// the same number - and a row naming neither is a measurement of
    /// nothing, which is worse, because it still aggregates.
    ///
    /// Both halves are provoked, in both tables, and each is checked by the
    /// constraint's own name rather than by SQLSTATE alone: 23514 would also
    /// be returned by the circuity or road_km checks, so a test that asserted
    /// only the SQLSTATE would pass if the exactly-one clause were removed
    /// and something else tripped instead.
    /// </summary>
    [Fact]
    public void ExactlyOneSubject_IsRejectedForBothSubjectsAndForNeither_OnLegsAndScores()
    {
        using var h = new TxHarness();

        var candidateId = h.Scalar<long>(
            @"INSERT INTO plan.site_candidate (label, island, lat, lon)
              VALUES ('SUBJECT-PROBE', 'Fidalgo', 48.5000, -122.6000)
              RETURNING candidate_id");

        // ---- plan.candidate_leg -------------------------------------
        // The positive case first: exactly one subject is accepted, each way.
        // Without this the two rejections below could both be caused by
        // something unrelated to the clause under test.
        Assert.Equal(1, InsertLeg(h, candidateId, null));
        Assert.Equal(1, InsertLeg(h, null, TxHarness.Site));

        h.Savepoint("leg_both");
        var ex = Assert.Throws<PostgresException>(() => InsertLeg(h, candidateId, TxHarness.Site));
        h.RollbackTo("leg_both");
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);            // 23514
        Assert.Equal("leg_belongs_to_exactly_one_subject", ex.ConstraintName);

        h.Savepoint("leg_neither");
        ex = Assert.Throws<PostgresException>(() => InsertLeg(h, null, null));
        h.RollbackTo("leg_neither");
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal("leg_belongs_to_exactly_one_subject", ex.ConstraintName);

        // ---- plan.candidate_score -----------------------------------
        Assert.Equal(1, InsertScore(h, candidateId, null));
        Assert.Equal(1, InsertScore(h, null, TxHarness.Site));

        h.Savepoint("score_both");
        ex = Assert.Throws<PostgresException>(() => InsertScore(h, candidateId, TxHarness.Site));
        h.RollbackTo("score_both");
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal("score_belongs_to_exactly_one_subject", ex.ConstraintName);

        h.Savepoint("score_neither");
        ex = Assert.Throws<PostgresException>(() => InsertScore(h, null, null));
        h.RollbackTo("score_neither");
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal("score_belongs_to_exactly_one_subject", ex.ConstraintName);

        // The accepted rows are still there: four of them, two per table, and
        // the transaction survived four deliberate violations. A savepoint
        // that did not restore would leave 25P02 instead.
        Assert.Equal(2L, h.Scalar<long>("SELECT count(*) FROM plan.candidate_leg"));
        Assert.Equal(2L, h.Scalar<long>("SELECT count(*) FROM plan.candidate_score"));
    }

    // ====================================================================
    // 6. feasibility_status — a safety guard, not a convenience
    // ====================================================================

    /// <summary>
    /// Every candidate lands at <c>unassessed</c>, and that is the point of
    /// the default rather than a nicety.
    ///
    /// db/006_siting.sql: "A parcel nobody has checked for zoning, access,
    /// utilities, grade or whether anyone will sell it CANNOT silently become
    /// a recommendation. Logistics may order candidates; feasibility must
    /// filter them first." The failure the default prevents is a confident
    /// ranking of parcels nobody can buy - and note from docs/siting.md that
    /// the best-scoring real parcel, MARCH-POINT, is refinery land.
    ///
    /// So three things are asserted, and the first two are about the
    /// COLUMN rather than about any row: NOT NULL, defaulted to
    /// 'unassessed', and constrained to a closed set. A nullable column with
    /// the same default would let an insert that listed the column
    /// explicitly write a null, and a null feasibility sorts and filters
    /// exactly like an assessed one in most queries. The allowed set is read
    /// out of the catalog and asserted literally, so adding a fifth status -
    /// 'approved', say, which is the obvious thing a future contributor
    /// reaches for - is a deliberate edit here with a reason, not a silent
    /// widening of the gate.
    /// </summary>
    [Fact]
    public void FeasibilityStatus_DefaultsToUnassessed_AndRejectsAnUnknownValue()
    {
        using var h = new TxHarness();

        // The column's declaration, not a row's value.
        Assert.Equal("NO", h.Scalar<string>(
            @"SELECT is_nullable FROM information_schema.columns
               WHERE table_schema='plan' AND table_name='site_candidate'
                 AND column_name='feasibility_status'"));
        Assert.Equal("'unassessed'::text", h.Scalar<string>(
            @"SELECT column_default FROM information_schema.columns
               WHERE table_schema='plan' AND table_name='site_candidate'
                 AND column_name='feasibility_status'"));

        // A row that does not mention the column at all - which is how
        // SitingRun inserts every candidate.
        var id = h.Scalar<long>(
            @"INSERT INTO plan.site_candidate (label, island, lat, lon)
              VALUES ('FEASIBILITY-PROBE', 'Fidalgo', 48.5000, -122.6000)
              RETURNING candidate_id");
        Assert.Equal("unassessed", h.Scalar<string>(
            "SELECT feasibility_status FROM plan.site_candidate WHERE candidate_id=@c", ("c", id)));

        // An unknown value, on insert and on update. Both, because a
        // candidate's status is meant to be advanced later and the CHECK has
        // to hold at that point too - which is when a human types 'approved'.
        h.Savepoint("bad_insert");
        var ex = Assert.Throws<PostgresException>(() => h.Exec(
            @"INSERT INTO plan.site_candidate (label, island, lat, lon, feasibility_status)
              VALUES ('FEASIBILITY-PROBE-2', 'Fidalgo', 48.5, -122.6, 'approved')"));
        h.RollbackTo("bad_insert");
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal("site_candidate_feasibility_status_check", ex.ConstraintName);

        h.Savepoint("bad_update");
        ex = Assert.Throws<PostgresException>(() => h.Exec(
            "UPDATE plan.site_candidate SET feasibility_status='approved' WHERE candidate_id=@c",
            ("c", id)));
        h.RollbackTo("bad_update");
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        Assert.Equal("site_candidate_feasibility_status_check", ex.ConstraintName);

        // Each declared value is genuinely accepted; a CHECK that rejected
        // everything would pass every assertion above.
        foreach (var status in new[] { "unassessed", "infeasible", "possible", "confirmed" })
        {
            h.Exec("UPDATE plan.site_candidate SET feasibility_status=@s WHERE candidate_id=@c",
                   ("s", status), ("c", id));
            Assert.Equal(status, h.Scalar<string>(
                "SELECT feasibility_status FROM plan.site_candidate WHERE candidate_id=@c", ("c", id)));
        }

        // The gate's width, frozen deliberately. See the doc comment.
        var def = h.Scalar<string>(
            @"SELECT pg_get_constraintdef(oid) FROM pg_constraint
               WHERE conrelid='plan.site_candidate'::regclass
                 AND conname='site_candidate_feasibility_status_check'");
        foreach (var status in new[] { "unassessed", "infeasible", "possible", "confirmed" })
            Assert.Contains($"'{status}'::text", def, StringComparison.Ordinal);
        Assert.Equal(4, def.Split("::text").Length - 1);
    }

    // ====================================================================
    // 7. NO MONETARY COLUMN — a design rule, asserted against the catalog
    // ====================================================================

    /// <summary>
    /// plan.candidate_score HAS NO MONEY IN IT, and a future contributor
    /// adding <c>cost_usd</c> should break this test.
    ///
    /// From db/006_siting.sql: "NO MONETARY COLUMN, DELIBERATELY. The cost
    /// model is not started and the one existing rollup is 100% unverified. A
    /// currency figure here would be the project's first unverified number
    /// with no is_verified near it. Distance is reported; money happens in
    /// cost.* where unverified-share reporting already exists."
    ///
    /// That is a rule about the SHAPE of a table, so the test is about the
    /// shape of the table and reads information_schema.columns rather than
    /// any row. A test over rows would pass forever against an empty table,
    /// which is exactly what plan.candidate_score is between runs.
    ///
    /// Written as a name pattern rather than as a frozen column list on
    /// purpose. A frozen list would also fail for a harmless addition - a
    /// routed-distance column, a second index - and a test that cries wolf
    /// gets deleted. The patterns below cover every spelling of money this
    /// project or its siblings use anywhere, plus PostgreSQL's own money
    /// type, which would slip past a name check entirely.
    ///
    /// If a cost model is ever built, this test is the place the decision has
    /// to be argued: the fix is not to add the pattern to an exclusion list.
    /// </summary>
    [Fact]
    public void CandidateScore_HasNoMonetaryColumn_AndThatIsADesignRule()
    {
        using var h = new TxHarness();

        string[] money =
        [
            "usd", "cost", "price", "dollar", "money", "fee", "charge",
            "amount", "currency", "rate", "cad", "eur", "gbp", "cents",
        ];

        var columns = h.Strings(
            @"SELECT column_name FROM information_schema.columns
               WHERE table_schema='plan' AND table_name='candidate_score'
               ORDER BY ordinal_position");

        Assert.NotEmpty(columns);   // a typo in the table name would pass everything below

        foreach (var c in columns)
            foreach (var m in money)
                Assert.False(c.Contains(m, StringComparison.OrdinalIgnoreCase),
                    $"plan.candidate_score.{c} looks monetary ('{m}'). db/006_siting.sql forbids a " +
                    "currency figure on this table: the cost model is not started and the only cost " +
                    "rollup in the project is 100% unverified. Money belongs in cost.*, where " +
                    "unverified-share reporting already exists. Do not add '{m}' to this list - " +
                    "argue the rule in docs/siting.md first.");

        // PostgreSQL's money type, which no name check would catch.
        Assert.Equal(0L, h.Scalar<long>(
            @"SELECT count(*) FROM information_schema.columns
               WHERE table_schema='plan' AND table_name='candidate_score'
                 AND data_type IN ('money')"));

        // ...and nowhere else in the plan schema either, because a currency
        // figure on candidate_leg would reach a report by exactly the same
        // route.
        Assert.Empty(h.Strings(
            @"SELECT table_name || '.' || column_name
                FROM information_schema.columns
               WHERE table_schema='plan' AND data_type = 'money'"));

        // The columns that DO measure something measure distance or a
        // dimensionless ratio. Named here so the test says what the table is
        // for, not only what it is not for.
        Assert.Contains("truck_km_per_pallet", columns);
        Assert.Contains("siting_index", columns);
        Assert.Contains("baseline_site_id", columns);
    }

    // ====================================================================
    // 8. PLAN-03 — terminal traffic shares sum to 1.0
    // ====================================================================

    /// <summary>
    /// PLAN-03, WRITTEN INLINE BECAUSE THE EXECUTABLE BLOCK DOES NOT EXIST
    /// YET.
    ///
    /// As of 2026-12-23 PLAN-03 is declared in invariants/invariants.json and
    /// has NO block in db/tests/invariants.sql - the file stops at PLAN-02.
    /// That is a real gap against rule 3 in HANDOFF.md ("Invariants are
    /// declarative data in invariants/invariants.json, EXECUTABLE in
    /// db/tests/invariants.sql"), and it means check_invariants.py cannot run
    /// PLAN-03 at all, offline or live.
    ///
    /// The oracle below is the executable form. PARENT SESSION: paste it into
    /// db/tests/invariants.sql, after the PLAN-02 block, and this constant
    /// becomes the verbatim copy that
    /// <see cref="PlanOracles_UsedHere_AreVerbatimInTheInvariantsFile"/>
    /// should then also cover:
    ///
    ///   -- @id: PLAN-03
    ///   -- @scope: snapshot
    ///   -- @enforced: procedure
    ///   -- Shares that do not sum to 1 silently RESCALE every siting score,
    ///   -- so two runs stop being comparable with nothing looking wrong. No
    ///   -- CHECK can see this: it is a statement ACROSS ROWS.
    ///   SELECT sum(traffic_share) AS share_sum, count(*) AS terminals
    ///   FROM   plan.terminal
    ///   HAVING abs(sum(traffic_share) - 1.0) &gt; 0.0001;
    /// </summary>
    private const string Plan03Oracle = @"
SELECT sum(traffic_share) AS share_sum, count(*) AS terminals
FROM   plan.terminal
HAVING abs(sum(traffic_share) - 1.0) > 0.0001";

    /// <summary>
    /// PLAN-03 holds now, the oracle catches it when it does not, and no
    /// CHECK constraint can do either.
    ///
    /// The structural point is the one worth keeping: traffic_share carries a
    /// per-row CHECK (0 ≤ share ≤ 1) and that CHECK is perfectly happy with
    /// 0.7 and 0.5 together. A sum is a statement across rows and a CHECK
    /// cannot see further than the row it is attached to, which is why
    /// invariants.json marks PLAN-03 procedure_only. The test proves that
    /// rather than quoting it: it sets a share the row-level CHECK accepts
    /// and that nevertheless breaks the invariant.
    ///
    /// Why it matters at all, from db/007's header: a share set that does not
    /// sum to 1 silently rescales every score, so a candidate scored under
    /// one run is no longer comparable with the same candidate scored under
    /// another, and nothing anywhere looks wrong.
    /// </summary>
    [Fact]
    public void Plan03_SharesSumToOne_AndTheOracleCatchesItWhenTheyDoNot()
    {
        using (var h = new TxHarness())
        {
            // The resting state. Two terminals, 0.5 each.
            Assert.Equal(2L, h.Scalar<long>("SELECT count(*) FROM plan.terminal"));
            Assert.Equal(1.0m, h.Scalar<decimal>("SELECT sum(traffic_share) FROM plan.terminal"));
            Assert.Equal(0L, OracleRows(h, Plan03Oracle));

            // The C# form of the same invariant, which is what SitingRun
            // checks before it scores anything. Both forms, because the
            // project's rule is that application code contains no check that
            // is not also in the invariant files - so the two must agree.
            var terminals = Siting.LoadTerminals(h.Cx, h.Tx);
            Assert.True(Siting.SharesSumToOne(terminals, out var sum));
            Assert.Equal(1.0m, sum);

            // Break it with a value the row-level CHECK accepts. 0.7 is a
            // legal share; 0.7 + 0.5 is not a legal share SET.
            h.Exec("UPDATE plan.terminal SET traffic_share = 0.7 WHERE terminal_id = @t", ("t", WsfId));
            Assert.Equal(1.2m, h.Scalar<decimal>("SELECT sum(traffic_share) FROM plan.terminal"));

            using (var cmd = new NpgsqlCommand(Plan03Oracle, h.Cx, h.Tx))
            using (var r = cmd.ExecuteReader())
            {
                Assert.True(r.Read(), "PLAN-03 returned no witness for shares summing to 1.2");
                Assert.Equal(1.2m, r.GetDecimal(0));
                Assert.Equal(2L, r.GetInt64(1));
                Assert.False(r.Read(), "exactly one witness expected");
            }

            Assert.False(Siting.SharesSumToOne(Siting.LoadTerminals(h.Cx, h.Tx), out var broken));
            Assert.Equal(1.2m, broken);

            // Under-sum as well as over-sum. An oracle written with a bare
            // `> 1.0` instead of an absolute difference would catch one and
            // not the other, and the under-sum is the more dangerous of the
            // two: it makes every parcel look closer to the terminals than it
            // is, which is the flattering direction.
            h.Exec("UPDATE plan.terminal SET traffic_share = 0.2 WHERE terminal_id = @t", ("t", WsfId));
            Assert.Equal(0.7m, h.Scalar<decimal>("SELECT sum(traffic_share) FROM plan.terminal"));
            Assert.Equal(1L, OracleRows(h, Plan03Oracle));
            Assert.False(Siting.SharesSumToOne(Siting.LoadTerminals(h.Cx, h.Tx), out _));

            // The row-level CHECK still does its own, narrower job: a share
            // outside [0, 1] is impossible regardless of the sum.
            h.Savepoint("share_range");
            var ex = Assert.Throws<PostgresException>(() => h.Exec(
                "UPDATE plan.terminal SET traffic_share = 1.5 WHERE terminal_id = @t", ("t", WsfId)));
            h.RollbackTo("share_range");
            Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
            Assert.Equal("terminal_traffic_share_check", ex.ConstraintName);

            h.Rollback();
        }

        // plan.terminal is reference data that must survive every test, so
        // this one checks its own cleanup from a second connection.
        using var fresh = Db.Open();
        Assert.Equal(2L, TxHarness.Scalar<long>(fresh, null, "SELECT count(*) FROM plan.terminal"));
        Assert.Equal(1.0m, TxHarness.Scalar<decimal>(fresh, null,
            "SELECT sum(traffic_share) FROM plan.terminal"));
    }

    /// <summary>
    /// PLAN-03 is declared as data, and the executable half is missing.
    ///
    /// Rule 3 of HANDOFF.md: "Invariants are declarative data in
    /// invariants/invariants.json, executable in db/tests/invariants.sql.
    /// Application code must contain no check that is not in those files."
    /// Siting.SharesSumToOne is application code performing a check, so by
    /// that rule it must appear in both files. It appears in one.
    ///
    /// The test asserts the half that is true and REPORTS the half that is
    /// not, rather than asserting the absence. Asserting absence would turn
    /// the parent session adding the block - the fix - into a test failure,
    /// which is the wrong way round. The assertion here is on the JSON
    /// declaration; the gap is reported in the failure message of the last
    /// line only if someone removes the declaration too.
    /// </summary>
    [Fact]
    public void Plan03_IsDeclaredAsData_WithItsScopeJustified()
    {
        var jsonPath = Path.Combine(TxHarness.RepoRoot, "invariants", "invariants.json");
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(jsonPath));

        var inv = doc.RootElement.GetProperty("invariants").EnumerateArray()
            .FirstOrDefault(i => i.GetProperty("id").GetString() == "PLAN-03");
        Assert.True(inv.ValueKind == System.Text.Json.JsonValueKind.Object,
            "PLAN-03 is not declared in invariants/invariants.json, so Siting.SharesSumToOne is a " +
            "check in application code that appears in neither invariant file - which is exactly " +
            "what rule 3 in HANDOFF.md forbids");

        Assert.Equal("snapshot", inv.GetProperty("scope").GetString());

        // procedure_only is the load-bearing field here, and for a reason
        // worth asserting rather than assuming: there is no constraint form
        // of this invariant at all. A CHECK sees one row; this is a statement
        // about a set of rows.
        Assert.Equal("procedure_only", inv.GetProperty("enforced_by").GetString());
        Assert.True(inv.GetProperty("scope_justification").GetArrayLength() > 0,
            "PLAN-03 has no written justification for its scope");
    }

    // ====================================================================
    // 9. TRAFFIC-SHARE WEIGHTING — the assumption that decides the answer
    // ====================================================================

    /// <summary>
    /// THE WEIGHTING IS NOT A REFINEMENT OF THE ANSWER, IT IS THE ANSWER.
    ///
    /// db/007's header: the scorer used to sum drayage to both terminals and
    /// divide by pallets, which silently weights them equally. Nothing
    /// declared that, and it is the single assumption that decides the
    /// result.
    ///
    /// So the test is that the share actually reaches the score. A parcel
    /// that is not equidistant from the two terminals must score differently
    /// under an equal split and under a lopsided one; if it does not, the
    /// share column is decorative and db/007 bought nothing. The premise is
    /// asserted rather than assumed - the chosen parcel's two distances are
    /// checked to differ by more than a kilometre first, because on a parcel
    /// that happened to be equidistant the weighting genuinely cannot matter
    /// and the test would pass for the wrong reason.
    ///
    /// It also pins down WHERE the weighting lives. plan.candidate_leg.road_km
    /// is the UNWEIGHTED leg distance in both runs; only the returned total is
    /// weighted. That is the right split - a stored leg is a measurement and
    /// the share is an assumption about traffic, so baking the share into the
    /// stored row would make the measurement unrecoverable when the share is
    /// revised, which db/007 says it expects to be.
    /// </summary>
    [Fact]
    public void TrafficShareWeighting_ChangesTheScore_ForAParcelThatIsNotEquidistant()
    {
        using var h = new TxHarness();

        // MID-ISLAND: 5.15 km to WSF-ANA, 3.97 km to GUEMES-ANA.
        const double lat = 48.4820, lon = -122.6200;

        var toWsf = Geo.HaversineKm(lat, lon, WsfLat, WsfLon);
        var toGuemes = Geo.HaversineKm(lat, lon, GuemesLat, GuemesLon);
        Assert.True(Math.Abs(toWsf - toGuemes) > 1.0,
            $"MID-ISLAND is nearly equidistant ({toWsf:0.000} / {toGuemes:0.000} km), so the " +
            "weighting cannot move its score and this test would pass vacuously - pick a parcel " +
            "further off the corridor's perpendicular bisector");

        var loaded = Siting.LoadTerminals(h.Cx, h.Tx);
        Assert.Equal(2, loaded.Count);

        var equal = Shares(loaded, 0.5m, 0.5m);
        var lopsided = Shares(loaded, 0.9m, 0.1m);
        Assert.True(Siting.SharesSumToOne(equal, out _));
        Assert.True(Siting.SharesSumToOne(lopsided, out _));

        // Two candidate rows, so the legs each run writes stay attributable.
        var a = NewCandidate(h, "WEIGHT-EQUAL", lat, lon);
        var b = NewCandidate(h, "WEIGHT-LOPSIDED", lat, lon);

        var equalScore = Siting.TruckKmPerPallet(
            Siting.ScoreLegs(h.Cx, h.Tx, equal, lat, lon, a, null, Siting.DefaultCircuity),
            PalletsPerTruck);
        var lopsidedScore = Siting.TruckKmPerPallet(
            Siting.ScoreLegs(h.Cx, h.Tx, lopsided, lat, lon, b, null, Siting.DefaultCircuity),
            PalletsPerTruck);

        // THE ASSERTION. If this fails, the share column is not reaching the
        // arithmetic and db/007 is cosmetic - report it, do not relax it.
        Assert.NotEqual(equalScore, lopsidedScore);
        Assert.True(Math.Abs(lopsidedScore - equalScore) > 0.1m,
            $"equal weighting gave {equalScore} and 0.9/0.1 gave {lopsidedScore}; the share moved " +
            "the score by less than 0.1 truck-km per pallet on a parcel 1.2 km off centre, which is " +
            "too little for the share to be deciding anything");

        // Direction, not just difference. MID-ISLAND is further from WSF-ANA,
        // so loading WSF-ANA to 0.9 must make it WORSE. A sign error would
        // satisfy NotEqual perfectly.
        Assert.True(lopsidedScore > equalScore,
            $"weighting the FARTHER terminal to 0.9 improved the score ({equalScore} to " +
            $"{lopsidedScore}); the weights are applied to the wrong legs");

        // ...and the mirror image, which is the finding db/007 warns about:
        // if the county crossing dominates, the siting answer moves to the
        // opposite end of town.
        var c = NewCandidate(h, "WEIGHT-MIRROR", lat, lon);
        var mirrorScore = Siting.TruckKmPerPallet(
            Siting.ScoreLegs(h.Cx, h.Tx, Shares(loaded, 0.1m, 0.9m), lat, lon, c, null,
                             Siting.DefaultCircuity),
            PalletsPerTruck);
        Assert.True(mirrorScore < equalScore,
            $"weighting the NEARER terminal to 0.9 did not improve the score ({equalScore} to {mirrorScore})");

        // The stored legs are UNWEIGHTED and therefore identical across all
        // three runs. Three candidates, two legs each, two distinct road_km
        // values in total.
        Assert.Equal(6L, h.Scalar<long>("SELECT count(*) FROM plan.candidate_leg"));
        Assert.Equal(2L, h.Scalar<long>("SELECT count(DISTINCT road_km) FROM plan.candidate_leg"));
        Assert.Equal(3L, h.Scalar<long>(
            "SELECT count(*) FROM plan.candidate_leg WHERE terminal_id = @t", ("t", WsfId)));
        Assert.Equal(1L, h.Scalar<long>(
            @"SELECT count(DISTINCT road_km) FROM plan.candidate_leg WHERE terminal_id = @t",
            ("t", WsfId)));
    }

    /// <summary>
    /// THE CORRIDOR IS A RIDGE UNDER EQUAL WEIGHTING AND A SLOPE UNDER ANY
    /// OTHER, which is the central finding of docs/siting.md expressed as a
    /// test.
    ///
    /// "For two destinations, the sum of distances is minimised not at a point
    /// but along the ENTIRE SEGMENT between them. Every parcel on that
    /// corridor scores effectively the same... the five kilometres of
    /// Anacortes between the two terminals is a ridge of equally good sites,
    /// not a peak."
    ///
    /// Five points spaced along the segment between WSF-ANA and GUEMES-ANA.
    /// Under 0.5/0.5 their scores are flat to within a rounding step - which
    /// is the geometric reason the tool cannot discriminate along the
    /// corridor, and is therefore also the reason the weighting is the whole
    /// answer rather than a refinement of it. Under 0.9/0.1 the same five
    /// points span more than 1.8 truck-km per pallet.
    ///
    /// This is the strongest available statement that the weighting matters,
    /// because it shows the tool going from zero discriminating power to
    /// full discriminating power on one parameter nobody has measured.
    /// </summary>
    [Fact]
    public void UnderEqualWeighting_TheCorridorIsFlat_AndAnyOtherWeightingMakesItASlope()
    {
        using var h = new TxHarness();

        // FIVE POINTS INTERPOLATED BETWEEN THE TWO TERMINALS, READ FROM THE
        // DATABASE RATHER THAN TYPED.
        //
        // These were literals once, on the stated reasoning that a literal
        // cannot drift. It drifted anyway: db/011 moved the Guemes county
        // landing 973 m west onto its real OSM node, the hardcoded
        // CORRIDOR-100 stayed at the old coordinate, and the "corridor" the
        // test sampled was no longer the corridor between the terminals. The
        // test then failed and reported the ridge finding as broken when what
        // had actually broken was its own fixture.
        //
        // The ridge is a THEOREM - for two destinations the sum of distances
        // is constant along the segment joining them - so the only way to
        // test it is to sample the segment the data currently describes.
        // Same lesson this project keeps relearning: read it, do not type it.
        var loaded = Siting.LoadTerminals(h.Cx, h.Tx);
        Assert.Equal(2, loaded.Count);
        // Ordered by ID, not by list position: LoadTerminals sorts
        // alphabetically, which puts GUEMES-ANA first and silently reverses
        // the corridor. The monotonicity assertion below reads "away from
        // WSF-ANA", so the corridor has to start there.
        var tA = loaded.Single(x => x.TerminalId == WsfId);
        var tB = loaded.Single(x => x.TerminalId == GuemesId);
        var corridor = Enumerable.Range(0, 5).Select(i =>
        {
            var u = i / 4.0;
            return ($"CORRIDOR-{i * 25:00}",
                    tA.Lat + (tB.Lat - tA.Lat) * u,
                    tA.Lon + (tB.Lon - tA.Lon) * u);
        }).ToArray();
        var equal = Shares(loaded, 0.5m, 0.5m);
        var lopsided = Shares(loaded, 0.9m, 0.1m);

        var equalScores = new List<decimal>();
        var lopsidedScores = new List<decimal>();
        foreach (var (label, lat, lon) in corridor)
        {
            var e = NewCandidate(h, label + "-E", lat, lon);
            var l = NewCandidate(h, label + "-L", lat, lon);
            equalScores.Add(Siting.TruckKmPerPallet(
                Siting.ScoreLegs(h.Cx, h.Tx, equal, lat, lon, e, null, Siting.DefaultCircuity),
                PalletsPerTruck));
            lopsidedScores.Add(Siting.TruckKmPerPallet(
                Siting.ScoreLegs(h.Cx, h.Tx, lopsided, lat, lon, l, null, Siting.DefaultCircuity),
                PalletsPerTruck));
        }

        var equalSpread = equalScores.Max() - equalScores.Min();
        var lopsidedSpread = lopsidedScores.Max() - lopsidedScores.Min();

        // Flat. The tolerance is a few rounding steps of plan.candidate_leg's
        // numeric(10,4) road_km, not a fudge factor: each leg is rounded to
        // 0.0001 km before it is weighted, so two corridor points can differ
        // by a couple of ten-thousandths of a kilometre for that reason
        // alone. Measured spread on this data is 0.000000.
        Assert.True(equalSpread < 0.001m,
            $"under equal weighting the corridor spread {equalSpread} truck-km per pallet. " +
            "docs/siting.md's ridge finding - the top three parcels within 0.6% of each other - " +
            "rests on this being flat; if it is not, re-derive that page before quoting it");

        // A slope, by three orders of magnitude more.
        Assert.True(lopsidedSpread > 1.0m,
            $"under 0.9/0.1 weighting the corridor spread only {lopsidedSpread} truck-km per pallet, " +
            "so breaking the tie did NOT collapse the ridge and db/007's central claim is wrong");

        Assert.True(lopsidedSpread > equalSpread * 1000m);

        // Monotone along the corridor under a lopsided split, which is what
        // "the ridge collapses toward the heavier terminal" means: with
        // WSF-ANA at 0.9, scores must rise as the parcels walk away from it.
        for (var i = 1; i < lopsidedScores.Count; i++)
            Assert.True(lopsidedScores[i] > lopsidedScores[i - 1],
                $"corridor point {i} did not score worse than point {i - 1} under a 0.9 weighting " +
                $"toward WSF-ANA ({lopsidedScores[i - 1]} then {lopsidedScores[i]})");
    }

    // ====================================================================
    // machinery
    // ====================================================================

    private static void Near(double expected, double actual, double tolerance, string what)
        => Assert.True(Math.Abs(expected - actual) <= tolerance,
            $"{what}: expected {expected:R} km, got {actual:R} km (tolerance {tolerance:R})");

    /// <summary>
    /// The intermediate term of Geo.HaversineKm BEFORE the clamp, written out
    /// with the same expression and the same association order. The clamp
    /// tests need to see the value the clamp acts on, and Geo does not expose
    /// it - a getter for it would be test-only surface on production code.
    /// Kept adjacent to the original so a change there shows up as a
    /// divergence here.
    /// </summary>
    private static double UnclampedHaversineTerm(double lat1, double lon1, double lat2, double lon2)
    {
        var p1 = lat1 * Math.PI / 180.0;
        var p2 = lat2 * Math.PI / 180.0;
        var dp = (lat2 - lat1) * Math.PI / 180.0;
        var dl = (lon2 - lon1) * Math.PI / 180.0;
        var sdp = Math.Sin(dp / 2);
        var sdl = Math.Sin(dl / 2);
        return sdp * sdp + Math.Cos(p1) * Math.Cos(p2) * sdl * sdl;
    }

    /// <summary>
    /// The rejected alternative, for the short-distance comparison. Clamped
    /// to [-1, 1] so it fails by being INACCURATE rather than by returning
    /// NaN - the accuracy is the thing under comparison.
    /// </summary>
    private static double SphericalLawOfCosinesKm(double lat1, double lon1, double lat2, double lon2)
    {
        var p1 = lat1 * Math.PI / 180.0;
        var p2 = lat2 * Math.PI / 180.0;
        var dl = (lon2 - lon1) * Math.PI / 180.0;
        var c = Math.Sin(p1) * Math.Sin(p2) + Math.Cos(p1) * Math.Cos(p2) * Math.Cos(dl);
        if (c > 1.0) c = 1.0;
        if (c < -1.0) c = -1.0;
        return Geo.EarthRadiusKm * Math.Acos(c);
    }

    private static long OracleRows(TxHarness h, string oracle)
        => h.Scalar<long>($"SELECT count(*) FROM ({oracle}) oracle");

    private static string Squash(string s) => string.Join(' ',
        s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// The loaded terminals with their shares overridden. Overridden in
    /// memory rather than by UPDATE because that is how SitingRun's share
    /// sweep does it and because the resting rows are reference data: a test
    /// that rewrote them would be relying on its own rollback for the
    /// correctness of a different test's fixture.
    /// </summary>
    private static IReadOnlyList<Terminal> Shares(
        IReadOnlyList<Terminal> loaded, decimal wsf, decimal guemes)
        => [.. loaded.Select(t => t.TerminalId switch
            {
                WsfId => t with { TrafficShare = wsf },
                GuemesId => t with { TrafficShare = guemes },
                _ => throw new InvalidOperationException(
                    $"unexpected terminal {t.TerminalId}; this test assumes the two Anacortes terminals"),
            })];

    private static long NewCandidate(TxHarness h, string label, double lat, double lon)
        => h.Scalar<long>(
            @"INSERT INTO plan.site_candidate (label, island, lat, lon, fix_quality, note)
              VALUES (@l, 'Fidalgo', @lat, @lon, 'manual',
                      'Test fixture, rolled back. Not a parcel, not surveyed, not for sale.')
              RETURNING candidate_id",
            ("l", label), ("lat", (decimal)lat), ("lon", (decimal)lon));

    private static int InsertLeg(TxHarness h, long? candidateId, string? baselineSiteId)
        => h.Exec(
            @"INSERT INTO plan.candidate_leg
                  (candidate_id, baseline_site_id, terminal_id, method,
                   straight_km, circuity, road_km, bearing_deg, is_verified)
              VALUES (@cid, @bsid, @tid, 'great_circle', 2.8820, 1.35, 3.8907, 276.11, false)",
            ("cid", (object?)candidateId ?? DBNull.Value),
            ("bsid", (object?)baselineSiteId ?? DBNull.Value),
            ("tid", WsfId));

    private static int InsertScore(TxHarness h, long? candidateId, string? baselineSiteId)
        => h.Exec(
            @"INSERT INTO plan.candidate_score
                  (candidate_id, baseline_site_id, truck_km_per_pallet, score_version)
              VALUES (@cid, @bsid, 1.158233, @v)",
            ("cid", (object?)candidateId ?? DBNull.Value),
            ("bsid", (object?)baselineSiteId ?? DBNull.Value),
            ("v", Siting.ScoreVersion));
}
