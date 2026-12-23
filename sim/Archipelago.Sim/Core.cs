using System.Text.Json;
using Npgsql;

namespace Archipelago.Sim;

/// <summary>
/// Connection plumbing. The DSN comes from the environment so no credential
/// is ever compiled in; the local development value is in
/// docs/local-postgres.md.
/// </summary>
public static class Db
{
    public const string DsnVariable = "ARCHIPELAGO_DSN";

    /// <summary>Opens a connection to <see cref="DsnVariable"/>.</summary>
    public static NpgsqlConnection Open()
    {
        var dsn = Environment.GetEnvironmentVariable(DsnVariable);
        if (string.IsNullOrWhiteSpace(dsn))
            throw new InvalidOperationException(
                $"{DsnVariable} is not set. See docs/local-postgres.md; the local value is " +
                "postgresql://postgres:...@127.0.0.1:5433/archipelago");

        var cx = new NpgsqlConnection(ToKeywordForm(dsn));
        cx.Open();
        return cx;
    }

    /// <summary>
    /// Npgsql's connection-string parser does not accept libpq URI form, and
    /// every other tool in this repo (psql, psycopg, the handoff) uses URIs.
    /// Rather than keep two spellings of the same DSN in the documentation,
    /// this converts one into the other.
    /// </summary>
    public static string ToKeywordForm(string dsn)
    {
        if (!dsn.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !dsn.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            return dsn;   // already keyword form

        var uri = new Uri(dsn);
        var b = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort ? 5432 : uri.Port,
            Database = uri.AbsolutePath.TrimStart('/'),
        };
        var userInfo = uri.UserInfo.Split(':', 2);
        if (userInfo.Length > 0 && userInfo[0].Length > 0) b.Username = Uri.UnescapeDataString(userInfo[0]);
        if (userInfo.Length > 1) b.Password = Uri.UnescapeDataString(userInfo[1]);
        return b.ConnectionString;
    }
}

/// <summary>
/// Runs a body inside one transaction, or joins one the caller already has.
///
/// The second case is what the test suite needs: a test opens a transaction,
/// runs several operations, asserts, and rolls back, so no test ever leaves a
/// row behind. The operations therefore must not commit on their own when a
/// transaction is already in flight.
/// </summary>
public static class Tx
{
    public static T Run<T>(NpgsqlConnection cx, NpgsqlTransaction? existing, Func<NpgsqlTransaction, T> body)
    {
        if (existing is not null) return body(existing);

        using var tx = cx.BeginTransaction();
        var result = body(tx);
        tx.Commit();
        return result;
    }
}

/// <summary>
/// THE INTERRUPTION SEAM.
///
/// Every operation that changes a quantity calls <see cref="Here"/> exactly
/// once, between the movement-ledger insert and the on-hand update. Today it
/// is a no-op. When shearline is wired in, the harness arms <see cref="Hook"/>
/// and the process dies at that point.
///
/// The seam exists NOW, before the harness does, because retrofitting one is
/// how you end up with a seam that sits wherever the code happened to be easy
/// to cut rather than where the interesting failure is. An interruption here
/// leaves a ledger row with no matching on-hand change, which is precisely
/// what LEDG-01 is written to detect and precisely what no snapshot oracle
/// could reconstruct afterwards.
/// </summary>
public static class Seam
{
    /// <summary>Armed by the harness. Null in ordinary runs.</summary>
    public static Action<string>? Hook;

    /// <summary>Count of seam crossings, for sanity-checking a run.</summary>
    public static long Crossings;

    public static void Here(string operation)
    {
        Interlocked.Increment(ref Crossings);
        Hook?.Invoke(operation);
    }
}

/// <summary>
/// Idempotency: an operation called twice with the same key returns the first
/// result and has no second effect.
/// </summary>
public static class Idem
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Returns the first result if this key has already been applied, else null.
    ///
    /// SELECT ... FOR UPDATE, as the plan specifies, serialises two concurrent
    /// callers that both hold an EXISTING key. It does NOT serialise two
    /// callers racing on a key that does not exist yet: there is no row to
    /// lock, so both pass this check. The primary key on ops.idempotency is
    /// what actually prevents the double apply in that case, and the loser
    /// gets a unique violation at Record() time rather than a silent second
    /// effect. That is the correct outcome and it is why the key is a primary
    /// key and not merely an index.
    /// </summary>
    public static T? Lookup<T>(NpgsqlConnection cx, NpgsqlTransaction tx, Guid key) where T : class
    {
        using var cmd = new NpgsqlCommand(
            "SELECT result FROM ops.idempotency WHERE idem_key = @k FOR UPDATE", cx, tx);
        cmd.Parameters.AddWithValue("k", key.ToString());
        var raw = cmd.ExecuteScalar() as string;
        if (raw is null) return null;

        // Diagnostics only. This is the single write a replay performs, it
        // touches no business data, and without it a caller stuck in a retry
        // loop is invisible.
        using var bump = new NpgsqlCommand(
            "UPDATE ops.idempotency SET replay_count = replay_count + 1 WHERE idem_key = @k", cx, tx);
        bump.Parameters.AddWithValue("k", key.ToString());
        bump.ExecuteNonQuery();

        return JsonSerializer.Deserialize<T>(raw, Json);
    }

    /// <summary>Records the key and the first result. Step (3) of every operation.</summary>
    public static void Record<T>(NpgsqlConnection cx, NpgsqlTransaction tx, Guid key,
                                 string operation, string siteId, string actor, T result)
    {
        using var cmd = new NpgsqlCommand(
            @"INSERT INTO ops.idempotency (idem_key, operation, site_id, result, actor)
              VALUES (@k, @op, @site, @r::jsonb, @actor)", cx, tx);
        cmd.Parameters.AddWithValue("k", key.ToString());
        cmd.Parameters.AddWithValue("op", operation);
        cmd.Parameters.AddWithValue("site", siteId);
        cmd.Parameters.AddWithValue("r", JsonSerializer.Serialize(result, Json));
        cmd.Parameters.AddWithValue("actor", actor);
        cmd.ExecuteNonQuery();
    }
}

/// <summary>Shared helpers for writing the ledger and moving on-hand quantity.</summary>
public static class Ledger
{
    /// <summary>
    /// Finds or creates the on-hand row for a grain, AT ZERO QUANTITY.
    ///
    /// Creating the row at zero is what makes "ledger row first, quantity
    /// second" possible at all: inv.movement.stored_item_id is a foreign key,
    /// so the row it names has to exist before the ledger entry can reference
    /// it, but creating a row with no quantity is not a quantity change. The
    /// sequence is therefore: row at zero, ledger says +40, seam, quantity
    /// becomes 40. An interruption at the seam leaves a zero-quantity row and
    /// a +40 ledger entry, which is a detectable, reconstructible
    /// inconsistency rather than a lost write.
    /// </summary>
    public static long EnsureStoredItem(
        NpgsqlConnection cx, NpgsqlTransaction tx, string siteId, string slotId,
        string clientCode, string itemNumber, string? huId, string? lotCode,
        DateOnly fifoDate, string uom)
    {
        using var cmd = new NpgsqlCommand(
            @"INSERT INTO inv.stored_item
                  (site_id, slot_id, client_code, item_number, hu_id, lot_code,
                   fifo_date, actual_qty, uom)
              VALUES (@site, @slot, @client, @item, @hu, @lot, @fifo, 0, @uom)
              ON CONFLICT (site_id, slot_id, client_code, item_number, hu_id, lot_code, fifo_date)
              DO UPDATE SET updated_utc = now()
              RETURNING stored_item_id", cx, tx);
        cmd.Parameters.AddWithValue("site", siteId);
        cmd.Parameters.AddWithValue("slot", slotId);
        cmd.Parameters.AddWithValue("client", clientCode);
        cmd.Parameters.AddWithValue("item", itemNumber);
        cmd.Parameters.AddWithValue("hu", (object?)huId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("lot", (object?)lotCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("fifo", fifoDate);
        cmd.Parameters.AddWithValue("uom", uom);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>Appends one movement row. Never updates, never deletes.</summary>
    public static long Append(
        NpgsqlConnection cx, NpgsqlTransaction tx, string tranType, string siteId,
        long storedItemId, string clientCode, string itemNumber, decimal qtyDelta,
        string uom, string actor, string? fromSlot = null, string? toSlot = null,
        string? huId = null, string? lotCode = null, string? reasonCode = null,
        string? orderNumber = null, long? receiptId = null, long? wqId = null,
        string? note = null)
    {
        using var cmd = new NpgsqlCommand(
            @"INSERT INTO inv.movement
                  (tran_type, site_id, stored_item_id, client_code, item_number,
                   from_slot, to_slot, hu_id, lot_code, qty_delta, uom,
                   reason_code, order_number, receipt_id, wq_id, actor, note)
              VALUES (@tt, @site, @sid, @client, @item, @from, @to, @hu, @lot,
                      @qty, @uom, @reason, @order, @receipt, @wq, @actor, @note)
              RETURNING movement_id", cx, tx);
        cmd.Parameters.AddWithValue("tt", tranType);
        cmd.Parameters.AddWithValue("site", siteId);
        cmd.Parameters.AddWithValue("sid", storedItemId);
        cmd.Parameters.AddWithValue("client", clientCode);
        cmd.Parameters.AddWithValue("item", itemNumber);
        cmd.Parameters.AddWithValue("from", (object?)fromSlot ?? DBNull.Value);
        cmd.Parameters.AddWithValue("to", (object?)toSlot ?? DBNull.Value);
        cmd.Parameters.AddWithValue("hu", (object?)huId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("lot", (object?)lotCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("qty", qtyDelta);
        cmd.Parameters.AddWithValue("uom", uom);
        cmd.Parameters.AddWithValue("reason", (object?)reasonCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("order", (object?)orderNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue("receipt", (object?)receiptId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("wq", (object?)wqId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("actor", actor);
        cmd.Parameters.AddWithValue("note", (object?)note ?? DBNull.Value);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>Applies the quantity change the ledger has already recorded.</summary>
    public static void ApplyQty(NpgsqlConnection cx, NpgsqlTransaction tx,
                                long storedItemId, decimal delta)
    {
        using var cmd = new NpgsqlCommand(
            @"UPDATE inv.stored_item
                 SET actual_qty = actual_qty + @d, updated_utc = now()
               WHERE stored_item_id = @id", cx, tx);
        cmd.Parameters.AddWithValue("d", delta);
        cmd.Parameters.AddWithValue("id", storedItemId);
        cmd.ExecuteNonQuery();
    }
}
