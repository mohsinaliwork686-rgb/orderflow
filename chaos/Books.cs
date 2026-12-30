using Npgsql;

namespace Orderflow.Chaos;

public sealed record OrderRow(Guid Id, string Key, string Status, long TotalCents, DateTime PlacedAt, DateTime? SettledAt);

/// <summary>A line in the provider's own books, not in our table: that is where a second charge would show.</summary>
public sealed record LedgerRow(Guid OrderId, string Kind, long AmountCents);

public sealed record ReservationRow(Guid OrderId, string Status);

/// <summary>What was put aside for an order and is still put aside.</summary>
public sealed record ReservedRow(Guid OrderId, string Sku, int Quantity);

/// <summary>What all four databases say at one moment.</summary>
public sealed record Books(
    IReadOnlyList<OrderRow> Orders,
    IReadOnlyList<LedgerRow> Ledger,
    IReadOnlyList<ReservationRow> Reservations,
    IReadOnlyList<ReservedRow> Reserved,
    IReadOnlyDictionary<string, int> Shelf)
{
    public static async Task<Books> ReadAsync() => new(
        await ReadAsync(
            "orders",
            "SELECT id, idempotency_key, status, total_cents, placed_at, settled_at FROM orders",
            row => new OrderRow(
                row.GetGuid(0), row.GetString(1), row.GetString(2), row.GetInt64(3), row.GetDateTime(4), row.IsDBNull(5) ? null : row.GetDateTime(5))),
        await ReadAsync(
            "payment_provider",
            "SELECT order_id, kind, amount_cents FROM ledger",
            row => new LedgerRow(row.GetGuid(0), row.GetString(1), row.GetInt64(2))),
        await ReadAsync("stock", "SELECT order_id, status FROM reservations", row => new ReservationRow(row.GetGuid(0), row.GetString(1))),
        await ReadAsync(
            "stock",
            "SELECT order_id, sku, quantity FROM reservation_lines JOIN reservations USING (order_id) WHERE status = 'Reserved'",
            row => new ReservedRow(row.GetGuid(0), row.GetString(1), row.GetInt32(2))),
        await ReadShelfAsync());

    public static async Task<IReadOnlyDictionary<string, int>> ReadShelfAsync() =>
        (await ReadAsync("stock", "SELECT sku, available FROM stock_items", row => (Sku: row.GetString(0), Available: row.GetInt32(1))))
            .ToDictionary(item => item.Sku, item => item.Available);

    private static async Task<List<T>> ReadAsync<T>(string database, string sql, Func<NpgsqlDataReader, T> read)
    {
        await using var connection = new NpgsqlConnection(
            $"Host=127.0.0.1;Port=5094;Database={database};Username=orderflow;Password=orderflow;Maximum Pool Size=1;GSS Encryption Mode=Disable");
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync())
        {
            rows.Add(read(reader));
        }

        return rows;
    }
}
