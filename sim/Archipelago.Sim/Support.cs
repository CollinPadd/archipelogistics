using Npgsql;

namespace Archipelago.Sim;

/// <summary>
/// SCAFFOLDING, not an operation.
///
/// Ship and IssueBol need an outbound order to ship against, and outbound
/// order creation is not one of the six operations the plan names. Rather
/// than quietly invent a seventh operation, the write lives here, clearly
/// labelled, with no idempotency key and no ledger row, because it moves no
/// quantity.
///
/// When outbound order creation becomes a real operation it moves to
/// Operations.cs, gains a key, and this file goes away. Until then nothing
/// here may change a quantity.
/// </summary>
public static class Support
{
    public static void EnsureOutboundOrder(
        NpgsqlConnection cx, NpgsqlTransaction tx, string siteId, string orderNumber,
        string clientCode, string itemNumber, decimal qty, string uom,
        string? destSite = null)
    {
        using (var cmd = new NpgsqlCommand(
            @"INSERT INTO shp.outbound_order
                  (site_id, order_number, client_code, order_type, status, dest_site)
              VALUES (@site, @ord, @client, 'launch', 'open', @dest)
              ON CONFLICT (site_id, order_number) DO NOTHING", cx, tx))
        {
            cmd.Parameters.AddWithValue("site", siteId);
            cmd.Parameters.AddWithValue("ord", orderNumber);
            cmd.Parameters.AddWithValue("client", clientCode);
            cmd.Parameters.AddWithValue("dest", (object?)destSite ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        using (var cmd = new NpgsqlCommand(
            @"INSERT INTO shp.outbound_line
                  (site_id, order_number, line_number, client_code, item_number,
                   qty_ordered, uom)
              VALUES (@site, @ord, 1, @client, @item, @qty, @uom)
              ON CONFLICT (site_id, order_number, line_number) DO NOTHING", cx, tx))
        {
            cmd.Parameters.AddWithValue("site", siteId);
            cmd.Parameters.AddWithValue("ord", orderNumber);
            cmd.Parameters.AddWithValue("client", clientCode);
            cmd.Parameters.AddWithValue("item", itemNumber);
            cmd.Parameters.AddWithValue("qty", qty);
            cmd.Parameters.AddWithValue("uom", uom);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Scalar helper for the smoke run's assertions.</summary>
    public static T Scalar<T>(NpgsqlConnection cx, NpgsqlTransaction tx, string sql,
                              params (string Name, object Value)[] ps)
    {
        using var cmd = new NpgsqlCommand(sql, cx, tx);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        var o = cmd.ExecuteScalar();
        return o is null or DBNull ? default! : (T)Convert.ChangeType(o, typeof(T))!;
    }
}
