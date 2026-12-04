using Microsoft.Data.Sqlite;

namespace ShopAssist.Core.Workflows;

public sealed class RefundCaseStore : IDisposable
{
    private readonly SqliteConnection _db;
    public RefundCaseStore(string dbPath = "shopassist.db")
    {
        _db = new SqliteConnection($"Data Source={dbPath}");
        _db.Open();

        using var create = _db.CreateCommand();
        create.CommandText = """
            CREATE TABLE IF NOT EXISTS RefundCases (
                CaseId      TEXT PRIMARY KEY,
                CustomerId  TEXT NOT NULL,
                OrderNumber TEXT NOT NULL,
                Amount      TEXT NOT NULL,
                Reason      TEXT NOT NULL,
                Status      TEXT NOT NULL,
                CreatedUtc  TEXT NOT NULL,
                DecidedBy   TEXT NULL,
                DecidedUtc  TEXT NULL
            );
            """;
        create.ExecuteNonQuery();
    }

    public void Add(RefundCase c)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO RefundCases (CaseId, CustomerId, OrderNumber, Amount, Reason, Status, CreatedUtc)
            VALUES ($id, $cust, $order, $amt, $reason, $status, $created);
            """;
        cmd.Parameters.AddWithValue("$id", c.CaseId);
        cmd.Parameters.AddWithValue("$cust", c.CustomerId);
        cmd.Parameters.AddWithValue("$order", c.OrderNumber);
        cmd.Parameters.AddWithValue("$amt", c.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$reason", c.Reason);
        cmd.Parameters.AddWithValue("$status", c.Status.ToString());
        cmd.Parameters.AddWithValue("$created", c.CreatedUtc.ToString("o"));
        cmd.ExecuteNonQuery();
    }
    public RefundCase? Get(string caseId)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT * FROM RefundCases WHERE CaseId = $id;";
        cmd.Parameters.AddWithValue("$id", caseId);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;

        return new RefundCase(
            r.GetString(0), r.GetString(1), r.GetString(2),
            decimal.Parse(r.GetString(3), System.Globalization.CultureInfo.InvariantCulture),
            r.GetString(4),
            Enum.Parse<CaseStatus>(r.GetString(5)),
            DateTime.Parse(r.GetString(6), null, System.Globalization.DateTimeStyles.RoundtripKind),
            r.IsDBNull(7) ? null : r.GetString(7),
            r.IsDBNull(8) ? null : DateTime.Parse(r.GetString(8), null, System.Globalization.DateTimeStyles.RoundtripKind));
    }

    /// <summary>
    /// Changes the status only if the case is still in the expected state.
    /// This is the idempotency guard: a case can be approved or completed once.
    /// Returns true if the change happened.
    /// </summary>
    public bool TryTransition(string caseId, CaseStatus from, CaseStatus to, string? decidedBy)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = """
            UPDATE RefundCases
            SET Status = $to, DecidedBy = COALESCE($by, DecidedBy), DecidedUtc = $now
            WHERE CaseId = $id AND Status = $from;
            """;
        cmd.Parameters.AddWithValue("$to", to.ToString());
        cmd.Parameters.AddWithValue("$from", from.ToString());
        cmd.Parameters.AddWithValue("$by", (object?)decidedBy ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("o"));
        cmd.Parameters.AddWithValue("$id", caseId);
        return cmd.ExecuteNonQuery() == 1;
    }
    public IReadOnlyList<RefundCase> Pending()
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT CaseId FROM RefundCases WHERE Status = 'PendingApproval' ORDER BY CreatedUtc;";
        var ids = new List<string>();
        using (var r = cmd.ExecuteReader())
            while (r.Read()) ids.Add(r.GetString(0));

        return ids.Select(id => Get(id)!).ToList();
    }
    public void Dispose() => _db.Dispose();
}
