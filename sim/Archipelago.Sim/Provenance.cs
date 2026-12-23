using Npgsql;

namespace Archipelago.Sim;

// =========================================================================
// PROVENANCE WRITES.
//
// WHERE THESE CALLS SIT, and it is the whole design:
//
//   (1) ledger row(s)        inv.movement
//   (1b) PROVENANCE          prov.source / prov.lineage   <- here
//   (2) Seam.Here(op)
//   (3) on-hand update       inv.stored_item.actual_qty
//   (4) idempotency key      ops.idempotency
//
// Provenance is written in step (1), WITH the ledger and BEFORE the seam,
// not after the quantity moves. The reason is the one db/004's header gives:
// "Descent has to be recorded as it happens or it is gone." Correlating it
// afterwards is impossible - two consumptions of the same item in the same
// minute are indistinguishable - so an interruption that lands between the
// quantity change and the genealogy write destroys the answer permanently.
// An interruption at the seam, with the genealogy already written, leaves a
// consistent and RECONSTRUCTIBLE state instead: the ledger says the
// components were consumed, the lineage says what they became, and only the
// on-hand number is behind. That is a repair job, not a lost fact.
//
// This ordering does not move or weaken the seam. The seam is still between
// the ledger and the on-hand update; provenance joins the ledger on the
// ledger's side of it, because provenance is a statement about the event and
// not about the balance.
//
// NOTE ON A DISCREPANCY WORTH KNOWING ABOUT, not resolved here.
// prov.source.entry_event's CHECK lists 'inbound_receipt_from_non_ferry_island',
// 'production_at_guemes' and 'inbound_receipt_external'. CONS-01's exemption
// list in invariants/invariants.json names the first two and 'consumption'.
// The lists are not the same list, and they should not be: 'consumption' is
// an EXIT event and can never be an entry, while 'inbound_receipt_external'
// is an entry that CONS-01 does not currently exempt. The schema is the
// stricter of the two here, so nothing is unaudited, but the mismatch is
// reported rather than papered over - adding a fourth exemption to the
// invariants file to make the two lists match is precisely the move that
// file calls a bug.
// =========================================================================

/// <summary>
/// The three CONS-01-facing entry events a <c>prov.source</c> row may claim.
/// Strings, not an enum, because the authoritative list is the CHECK
/// constraint in db/004 and a C# enum would be a second copy of it that could
/// drift. These constants exist so a typo is a compile error at the call
/// site rather than a constraint violation at run time.
/// </summary>
public static class EntryEvent
{
    /// <summary>
    /// Raw material by charter from Sinclair, Burrows, Waldron, Blakely,
    /// Cypress, Decatur, Center or Obstruction. A CONS-01 exemption: the
    /// origin is outside the modeled network, so there is no prior on-hand
    /// record to conserve against.
    /// </summary>
    public const string NonFerryIsland = "inbound_receipt_from_non_ferry_island";

    /// <summary>
    /// Components consumed, finished good created. A CONS-01 exemption
    /// because unit count legitimately does not conserve; the BOM
    /// relationship conserves instead.
    /// </summary>
    public const string ProductionAtGuemes = "production_at_guemes";

    /// <summary>
    /// An ordinary inbound receipt from off-network. NOT a CONS-01 exemption
    /// - see the file header - and accepted by prov.source only so that a
    /// receipt whose origin is a mainland supplier still produces a source
    /// row rather than no row at all.
    /// </summary>
    public const string External = "inbound_receipt_external";
}

/// <summary>The relations prov.lineage.relation may take, per db/004's CHECK.</summary>
public static class LineageRelation
{
    public const string Received = "received";
    public const string Moved = "moved";
    public const string KitConsumed = "kit_consumed";
    public const string Split = "split";
    public const string TransferIn = "transfer_in";
}

/// <summary>
/// What a caller declares about where material came from, when the material
/// is entering the modeled universe.
///
/// <para><c>OriginIsland</c> is free text and <c>OriginSite</c> is a
/// <c>loc.site</c> reference, matching db/004: the non-ferry islands are not
/// modeled as sites precisely because they are outside the network, which is
/// the same fact that makes the receipt exempt.</para>
/// </summary>
public sealed record SourceDeclaration(
    string EntryEvent,
    string? OriginIsland = null,
    string? OriginSite = null)
{
    /// <summary>
    /// WHAT AN UNDECLARED ORIGIN LOOKS LIKE, and why it is a row rather than
    /// an absence.
    ///
    /// db/004 requires a non-production entry to name an origin
    /// (<c>external_entry_names_an_origin</c>). A caller that names none is
    /// not thereby excused from provenance: skipping the prov.source row
    /// would make PROV-01 unsatisfiable for that stock and would hide the
    /// gap, whereas writing the literal string below makes the gap a value
    /// that a query can find and count.
    ///
    /// It is deliberately not a plausible place name. 'UNDECLARED' cannot be
    /// mistaken for an island, which is the failure mode of every
    /// placeholder that looks like data.
    /// </summary>
    public const string UndeclaredOrigin = "UNDECLARED";

    /// <summary>
    /// The fallback used when an operation is called without a declaration.
    /// Existing callers - the smoke run, the travel run, the Step D suite -
    /// predate provenance and name no origin; they get a source row that
    /// says so rather than silently getting none.
    /// </summary>
    // Fully qualified: this record's own primary-constructor parameter is
    // also called EntryEvent, so the bare name resolves to the parameter and
    // not to the constants class.
    public static SourceDeclaration Undeclared { get; } =
        new(global::Archipelago.Sim.EntryEvent.External, OriginIsland: UndeclaredOrigin);
}

/// <summary>One row of <c>prov.v_origin</c>, for reporting.</summary>
public sealed record OriginRow(
    long StoredItemId, long SourceId, string EntryEvent, string? OriginIsland,
    string? OriginSite, string SourceItemNumber, string? SourceLotCode,
    decimal QtyContributed, int Depth);

public static class Prov
{
    /// <summary>
    /// Records an entry into the modeled universe and returns its source id.
    ///
    /// This row IS the trust boundary made auditable. CONS-01's exemptions
    /// are the points where conservation legitimately does not hold, and
    /// db/004's header is blunt about the consequence: "a trust boundary with
    /// no record of what crossed it is an unauditable hole". The entry_event
    /// column names which exemption the entry is claiming, so the question
    /// "what came in under which exemption, and how much" is answerable by
    /// query instead of by argument.
    /// </summary>
    public static long RecordSource(
        NpgsqlConnection cx, NpgsqlTransaction tx, string siteId,
        SourceDeclaration decl, string clientCode, string itemNumber,
        decimal qtyEntered, string uom, string actor,
        string? lotCode = null, long? receiptId = null, long? sailingId = null)
    {
        using var cmd = new NpgsqlCommand(
            @"INSERT INTO prov.source
                  (site_id, entry_event, origin_island, origin_site, receipt_id,
                   sailing_id, client_code, item_number, lot_code, qty_entered,
                   uom, actor)
              VALUES (@site, @ev, @island, @osite, @receipt, @sailing, @client,
                      @item, @lot, @qty, @uom, @actor)
              RETURNING source_id", cx, tx);
        cmd.Parameters.AddWithValue("site", siteId);
        cmd.Parameters.AddWithValue("ev", decl.EntryEvent);
        cmd.Parameters.AddWithValue("island", (object?)decl.OriginIsland ?? DBNull.Value);
        cmd.Parameters.AddWithValue("osite", (object?)decl.OriginSite ?? DBNull.Value);
        cmd.Parameters.AddWithValue("receipt", (object?)receiptId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("sailing", (object?)sailingId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("client", clientCode);
        cmd.Parameters.AddWithValue("item", itemNumber);
        cmd.Parameters.AddWithValue("lot", (object?)lotCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("qty", qtyEntered);
        cmd.Parameters.AddWithValue("uom", uom);
        cmd.Parameters.AddWithValue("actor", actor);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>
    /// The root edge: this on-hand row descends from an external source.
    /// <c>exactly_one_ancestor</c> in db/004 means a root edge names a source
    /// and no parent, which is what lets <c>prov.v_origin</c> walk to the
    /// root without a special case there.
    /// </summary>
    public static long LinkToSource(
        NpgsqlConnection cx, NpgsqlTransaction tx, string siteId,
        long childStoredItemId, long sourceId, string relation,
        decimal qtyContributed, long? movementId = null)
        => Insert(cx, tx, siteId, childStoredItemId, null, sourceId, relation,
                  qtyContributed, movementId);

    /// <summary>
    /// A descent edge: this on-hand row descends from another on-hand row.
    ///
    /// Returns -1 and writes nothing when parent and child are the same row.
    /// That is not a silent failure: a putaway whose destination grain is the
    /// destination it started in has not created a descendant, it has
    /// touched one row, and <c>no_self_descent</c> would reject the edge
    /// anyway. Declining to write it keeps the caller free of a special case
    /// that would otherwise have to be repeated at every move site.
    /// </summary>
    public static long LinkToParent(
        NpgsqlConnection cx, NpgsqlTransaction tx, string siteId,
        long childStoredItemId, long parentStoredItemId, string relation,
        decimal qtyContributed, long? movementId = null)
    {
        if (childStoredItemId == parentStoredItemId) return -1;
        return Insert(cx, tx, siteId, childStoredItemId, parentStoredItemId, null,
                      relation, qtyContributed, movementId);
    }

    private static long Insert(
        NpgsqlConnection cx, NpgsqlTransaction tx, string siteId,
        long childStoredItemId, long? parentStoredItemId, long? sourceId,
        string relation, decimal qtyContributed, long? movementId)
    {
        using var cmd = new NpgsqlCommand(
            @"INSERT INTO prov.lineage
                  (site_id, child_stored_item_id, parent_stored_item_id, source_id,
                   relation, qty_contributed, movement_id)
              VALUES (@site, @child, @parent, @source, @rel, @qty, @mv)
              RETURNING lineage_id", cx, tx);
        cmd.Parameters.AddWithValue("site", siteId);
        cmd.Parameters.AddWithValue("child", childStoredItemId);
        cmd.Parameters.AddWithValue("parent", (object?)parentStoredItemId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("source", (object?)sourceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("rel", relation);
        cmd.Parameters.AddWithValue("qty", qtyContributed);
        cmd.Parameters.AddWithValue("mv", (object?)movementId ?? DBNull.Value);
        return (long)cmd.ExecuteScalar()!;
    }

    // ------------------------------------------------------------- read

    /// <summary>
    /// THE QUESTION THE WHOLE EXERCISE IS FOR: every external origin this
    /// on-hand row descends from, after the things it descends from may no
    /// longer hold any quantity.
    ///
    /// Note what this does NOT join to: inv.stored_item.actual_qty. The
    /// answer must not depend on the ancestors still having stock, because
    /// the case it exists for is precisely the one where they have been
    /// consumed to zero. A lineage walk that filtered on a positive balance
    /// would work perfectly in every test that never consumed anything.
    /// </summary>
    public static IReadOnlyList<OriginRow> Origins(
        NpgsqlConnection cx, NpgsqlTransaction? tx, long storedItemId)
    {
        using var cmd = new NpgsqlCommand(
            @"SELECT stored_item_id, source_id, entry_event, origin_island,
                     origin_site, source_item_number, source_lot_code,
                     qty_contributed, depth
                FROM prov.v_origin
               WHERE stored_item_id = @id
               ORDER BY origin_island NULLS LAST, source_item_number, source_id", cx, tx);
        cmd.Parameters.AddWithValue("id", storedItemId);
        using var r = cmd.ExecuteReader();
        var rows = new List<OriginRow>();
        while (r.Read())
            rows.Add(new OriginRow(
                r.GetInt64(0), r.GetInt64(1), r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4),
                r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6),
                r.GetDecimal(7), r.GetInt32(8)));
        return rows;
    }

    // ---------------------------------------------------------- oracles
    //
    // The executable form of both invariants lives in db/tests/invariants.sql
    // and the declarative form in invariants/invariants.json, per rule 3:
    // "Application code must contain no check that is not in those files."
    // These two helpers RUN those queries; they do not restate them. The SQL
    // is kept textually identical to the blocks in invariants.sql so that a
    // change to one is visibly a change to the other.

    /// <summary>
    /// PROV-01 as a count. Zero means every on-hand row descends from at
    /// least one prov.source row. Any other number is a witness count.
    /// </summary>
    public static long Prov01Violations(NpgsqlConnection cx, NpgsqlTransaction? tx)
    {
        using var cmd = new NpgsqlCommand(
            @"SELECT count(*) FROM inv.stored_item si
               WHERE NOT EXISTS (SELECT 1 FROM prov.v_origin o
                                  WHERE o.stored_item_id = si.stored_item_id)", cx, tx);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>
    /// PROV-02 as a count. Zero means the lineage graph is acyclic.
    ///
    /// The walk carries its own visited set and a depth ceiling, so it
    /// terminates on a cyclic graph instead of becoming the symptom it is
    /// meant to report. Same shape as HU-01.
    /// </summary>
    public static long Prov02Violations(NpgsqlConnection cx, NpgsqlTransaction? tx)
    {
        using var cmd = new NpgsqlCommand(
            @"WITH RECURSIVE walk AS (
                  SELECT l.lineage_id, l.child_stored_item_id AS root,
                         l.parent_stored_item_id AS node, 1 AS depth,
                         ARRAY[l.child_stored_item_id] AS seen
                  FROM   prov.lineage l
                  WHERE  l.parent_stored_item_id IS NOT NULL
                UNION ALL
                  SELECT w.lineage_id, w.root, l.parent_stored_item_id, w.depth + 1,
                         w.seen || w.node
                  FROM   walk w
                  JOIN   prov.lineage l ON l.child_stored_item_id = w.node
                  WHERE  l.parent_stored_item_id IS NOT NULL
                    AND  NOT (w.node = ANY(w.seen))
                    AND  w.depth < 50)
              SELECT count(*) FROM walk
               WHERE node = ANY(seen) OR depth >= 50", cx, tx);
        return (long)cmd.ExecuteScalar()!;
    }
}
