using Dapper;
using Npgsql;
using Sotokoi.Api.Infrastructure;
using Sotokoi.Api.Models;

namespace Sotokoi.Api.Services;

/// <summary>Dashboard figures and monthly reports, for all Sotokoi or one Kabilo.</summary>
public class ReportService(NpgsqlDataSource db, CurrentUser me)
{
    /// <summary>The same numbers as the monthly collection report. kabilo = null means all Sotokoi.</summary>
    public async Task<DashboardData> DashboardAsync(string period, string? kabilo, KabiloScope? scope = null)
    {
        period = PeriodText.Validate(period);
        scope ??= new KabiloScope(true, []);
        await using var conn = await db.OpenConnectionAsync();
        var data = await conn.QuerySingleAsync<DashboardData>(
            """
            WITH t AS (
                SELECT t.tap_id, t.status
                FROM taps t
                JOIN households h ON h.household_id = t.household_id
                JOIN compounds c ON c.compound_id = h.compound_id
                JOIN kabilos k ON k.kabilo_id = c.kabilo_id
                WHERE t.deleted_at IS NULL AND (@kabilo::text IS NULL OR k.name = @kabilo)
                  AND (@all OR k.name = ANY(@names))
            ),
            m AS (SELECT to_date(@period || '-01', 'YYYY-MM-DD') AS first_day,
                         (to_date(@period || '-01', 'YYYY-MM-DD') + interval '1 month')::date AS next_month),
            reg AS (SELECT * FROM v_tap_register WHERE (@kabilo::text IS NULL OR kabilo = @kabilo) AND (@all OR kabilo = ANY(@names)))
            SELECT
                (SELECT count(*) FROM t)::int AS taps_registered,
                (SELECT count(*) FROM meter_readings r JOIN t USING (tap_id) WHERE r.period = @period)::int AS meters_read,
                (SELECT count(*) FROM t
                  WHERE t.status = 'connected'
                    AND NOT EXISTS (SELECT 1 FROM meter_readings r WHERE r.tap_id = t.tap_id AND r.period = @period)
                    AND NOT EXISTS (SELECT 1 FROM reading_skips s WHERE s.tap_id = t.tap_id AND s.period = @period))::int
                    AS meters_remaining,
                (SELECT COALESCE(sum(r.units), 0) FROM meter_readings r JOIN t USING (tap_id)
                  WHERE r.period = @period)::bigint AS total_units,
                (SELECT COALESCE(sum(b.amount), 0) FROM bills b JOIN t USING (tap_id) WHERE b.period = @period) AS billed,
                (SELECT COALESCE(sum(CASE WHEN p.reverses_payment_id IS NULL THEN p.amount ELSE -p.amount END), 0)
                   FROM payments p JOIN t USING (tap_id), m
                  WHERE p.payment_type = 'water_bill' AND p.paid_on >= m.first_day AND p.paid_on < m.next_month) AS collected,
                (SELECT COALESCE(sum(total_balance), 0) FROM reg) AS outstanding,
                (SELECT count(*) FROM v_bill_balance b JOIN t USING (tap_id)
                  WHERE b.period = @period AND b.payment_status = 'paid')::int AS households_paid,
                (SELECT count(*) FROM reg WHERE total_balance > 0)::int AS households_owing,
                (SELECT count(*) FROM reg WHERE connection_status = 'due_for_disconnection')::int AS due_for_disconnection,
                (SELECT count(*) FROM t WHERE t.status IN ('disconnected', 'reconnection_fee_paid'))::int AS disconnected,
                (SELECT count(*) FROM reconnections rc
                   JOIN disconnections d ON d.disconnection_id = rc.disconnection_id
                   JOIN t ON t.tap_id = d.tap_id, m
                  WHERE rc.reconnected_on >= m.first_day AND rc.reconnected_on < m.next_month)::int AS reconnected_this_month,
                (SELECT COALESCE(sum(CASE WHEN p.reverses_payment_id IS NULL THEN p.amount ELSE -p.amount END), 0)
                   FROM payments p JOIN t USING (tap_id), m
                  WHERE p.payment_type = 'reconnection_fee' AND p.paid_on >= m.first_day AND p.paid_on < m.next_month)
                    AS reconnection_fees_collected
            """, new { period, kabilo, all = scope.All, names = scope.All ? new[] { "*" } : scope.Names });
        data.Period = period;
        data.Kabilo = kabilo;
        return data;
    }

    /// <summary>Home screen figures for the person logged in, limited to the Kabilos they may see.</summary>
    public async Task<DashboardData> DashboardForMeAsync(string period, string? kabilo)
    {
        await using var conn = await db.OpenConnectionAsync();
        var scope = await KabiloScope.LoadAsync(conn, me);
        if (kabilo is not null && !scope.Allows(kabilo))
            throw AppException.Forbidden($"You are not assigned to {kabilo}.");
        return await DashboardAsync(period, kabilo, scope);
    }

    /// <summary>Administrators always; anyone else only when the administrator has switched reports on for them.</summary>
    private async Task<KabiloScope> ReportScopeAsync(NpgsqlConnection conn)
    {
        if (!me.IsAdmin)
        {
            var allowed = await conn.ExecuteScalarAsync<bool>(
                "SELECT can_view_reports FROM users WHERE user_id = @Id AND active", new { me.Id });
            if (!allowed)
                throw AppException.Forbidden("Community reports are for the administrator. Ask the administrator if you need to see them.");
        }
        return await KabiloScope.LoadAsync(conn, me);
    }

    /// <summary>The same figures for each Kabilo side by side, plus the village total.</summary>
    public async Task<List<DashboardData>> KabiloComparisonAsync(string period)
    {
        await using var conn = await db.OpenConnectionAsync();
        var scope = await ReportScopeAsync(conn);
        var names = (await conn.QueryAsync<string>("SELECT name FROM kabilos ORDER BY name")).Where(scope.Allows).ToList();
        var rows = new List<DashboardData>();
        foreach (var name in names) rows.Add(await DashboardAsync(period, name, scope));
        // a total only when there is more than one Kabilo to add up
        if (names.Count > 1) rows.Add(await DashboardAsync(period, null, scope));
        return rows;
    }

    /// <summary>Every payment received in the month, for the whole community, grouped by Kabilo.</summary>
    public async Task<List<PaymentReportLine>> PaymentsForMonthAsync(string period)
    {
        period = PeriodText.Validate(period);
        await using var conn = await db.OpenConnectionAsync();
        var scope = await ReportScopeAsync(conn);
        return (await conn.QueryAsync<PaymentReportLine>(
            """
            SELECT k.name AS kabilo, p.receipt_no, p.paid_on, p.tap_id, h.head_name AS household_name,
                   c.compound_no, c.compound_name, p.payment_type, p.method,
                   CASE WHEN p.reverses_payment_id IS NULL THEN p.amount ELSE -p.amount END AS amount,
                   CASE WHEN @isAdmin THEN u.full_name || ' (' || u.member_code || ')' ELSE u.full_name END AS received_by
            FROM payments p
            JOIN taps t ON t.tap_id = p.tap_id
            JOIN households h ON h.household_id = t.household_id
            JOIN compounds c ON c.compound_id = h.compound_id
            JOIN kabilos k ON k.kabilo_id = c.kabilo_id
            JOIN users u ON u.user_id = p.received_by
            WHERE p.paid_on >= to_date(@period || '-01', 'YYYY-MM-DD')
              AND p.paid_on < to_date(@period || '-01', 'YYYY-MM-DD') + interval '1 month'
              AND (@all OR k.name = ANY(@names))
            ORDER BY k.name, p.receipt_no
            """, new { period, isAdmin = me.IsAdmin, all = scope.All, names = scope.All ? new[] { "*" } : scope.Names })).ToList();
    }

    /// <summary>The payments this member received in the month: their own receipts, never anyone else's.</summary>
    public async Task<MyCollections> MyCollectionsAsync(int userId, string period)
    {
        period = PeriodText.Validate(period);
        await using var conn = await db.OpenConnectionAsync();
        var lines = (await conn.QueryAsync<MyCollectionLine>(
            """
            SELECT p.receipt_no, p.paid_on, p.tap_id, h.head_name AS household_name, c.compound_name, p.method,
                   CASE WHEN p.reverses_payment_id IS NULL THEN p.amount ELSE -p.amount END AS amount,
                   (p.reverses_payment_id IS NOT NULL) AS is_reversal,
                   EXISTS (SELECT 1 FROM payments r WHERE r.reverses_payment_id = p.payment_id) AS reversed
            FROM payments p
            JOIN taps t ON t.tap_id = p.tap_id
            JOIN households h ON h.household_id = t.household_id
            JOIN compounds c ON c.compound_id = h.compound_id
            WHERE p.received_by = @userId
              AND p.paid_on >= to_date(@period || '-01', 'YYYY-MM-DD')
              AND p.paid_on < to_date(@period || '-01', 'YYYY-MM-DD') + interval '1 month'
            ORDER BY p.receipt_no DESC
            """, new { userId, period })).ToList();

        // Reversed payments and the reversal entries themselves are shown but not counted
        var counted = lines.Where(l => !l.Reversed && !l.IsReversal).ToList();
        return new MyCollections
        {
            Period = period,
            Total = counted.Sum(l => l.Amount),
            Count = counted.Count,
            ByMethod = counted.GroupBy(l => l.Method)
                .Select(g => new MyMethodTotal { Method = g.Key, Amount = g.Sum(l => l.Amount), Count = g.Count() })
                .OrderByDescending(m => m.Amount).ToList(),
            Lines = lines
        };
    }

    /// <summary>A read-only copy of what this member collected, as a spreadsheet-friendly CSV file.</summary>
    public async Task<(byte[] Bytes, string FileName)> MyCollectionsCsvAsync(string period)
    {
        period = PeriodText.Validate(period);
        if (!me.IsAdmin)
        {
            await using var conn = await db.OpenConnectionAsync();
            var allowed = await conn.ExecuteScalarAsync<bool>(
                "SELECT can_download_collections FROM users WHERE user_id = @Id AND active", new { me.Id });
            if (!allowed) throw AppException.Forbidden("Downloading is not switched on for your account. Ask the administrator.");
        }
        var data = await MyCollectionsAsync(me.Id, period);
        static string Q(string? v) => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Receipt,Date,Household,Compound,Tap,Method,Amount,Note");
        foreach (var l in data.Lines)
            sb.AppendLine(string.Join(",", l.ReceiptNo.ToString("00000"), l.PaidOn.ToString("yyyy-MM-dd"), Q(l.HouseholdName),
                Q(l.CompoundName), l.TapId, l.Method, l.Amount.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                l.Reversed ? "reversed" : l.IsReversal ? "reversal" : ""));
        sb.AppendLine($",,,,,Total,{data.Total.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)},");
        var bytes = new System.Text.UTF8Encoding(true).GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return (bytes, $"My-collections-{period}.csv");
    }

    /// <summary>Every tap owing money, biggest debt first.</summary>
    public async Task<IEnumerable<TapRegisterRow>> OutstandingAsync(string? kabilo)
    {
        await using var conn = await db.OpenConnectionAsync();
        var scope = await ReportScopeAsync(conn);
        return await conn.QueryAsync<TapRegisterRow>(
            """
            SELECT * FROM v_tap_register
            WHERE total_balance > 0 AND (@kabilo::text IS NULL OR kabilo = @kabilo)
              AND (@all OR kabilo = ANY(@names))
            ORDER BY total_balance DESC
            """, new { kabilo, all = scope.All, names = scope.All ? new[] { "*" } : scope.Names });
    }
}
