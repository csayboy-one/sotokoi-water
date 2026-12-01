using Dapper;
using Npgsql;
using Sotokoi.Api.Infrastructure;
using Sotokoi.Api.Models;
using Sotokoi.Api.Pdf;

namespace Sotokoi.Api.Services;

/// <summary>The water rate, fees and other values the administrator can change without new code.</summary>
public class SettingsService(NpgsqlDataSource db, CurrentUser me, AuditService audit, IConfiguration config)
{
    /// <summary>The letterhead for bills, receipts and reports. Falls back to appsettings.json if the table is empty.</summary>
    public async Task<CommitteeInfo> GetLetterheadAsync()
    {
        await using var conn = await db.OpenConnectionAsync();
        var row = await conn.QuerySingleOrDefaultAsync<LetterheadRow>(
            "SELECT name, village, region, phones, email FROM letterhead WHERE letterhead_id = 1");
        return row is null
            ? CommitteeInfo.From(config)
            : new CommitteeInfo(row.Name, row.Village, row.Region, row.Phones, row.Email);
    }

    public async Task UpdateLetterheadAsync(LetterheadRequest req)
    {
        var name = (req.Name ?? "").Trim();
        var village = (req.Village ?? "").Trim();
        var region = (req.Region ?? "").Trim();
        var phones = (req.Phones ?? "").Trim();
        var email = (req.Email ?? "").Trim();
        if (name == "") throw AppException.BadRequest("Enter the committee name.");
        if (new[] { name, village, region, phones, email }.Any(v => v.Length > 120))
            throw AppException.BadRequest("Each line can be at most 120 characters.");
        if (email != "" && !email.Contains('@')) throw AppException.BadRequest("That email address does not look right.");

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var before = await conn.QuerySingleOrDefaultAsync<LetterheadRow>(
            "SELECT name, village, region, phones, email FROM letterhead WHERE letterhead_id = 1 FOR UPDATE", transaction: tx);
        await conn.ExecuteAsync(
            """
            INSERT INTO letterhead (letterhead_id, name, village, region, phones, email, changed_by)
            VALUES (1, @name, @village, @region, @phones, @email, @Id)
            ON CONFLICT (letterhead_id) DO UPDATE
               SET name = EXCLUDED.name, village = EXCLUDED.village, region = EXCLUDED.region,
                   phones = EXCLUDED.phones, email = EXCLUDED.email,
                   changed_at = now(), changed_by = EXCLUDED.changed_by
            """, new { name, village, region, phones, email, me.Id }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "update", "letterhead", "1", before,
            new { name, village, region, phones, email });
        await tx.CommitAsync();
    }

    // Only these keys may be changed, and all of them are whole numbers.
    private static readonly HashSet<string> Editable =
    [
        "water_rate_per_unit", "reconnection_fee", "unpaid_months_to_disconnect",
        "days_until_overdue", "next_receipt_no"
    ];

    public async Task<Dictionary<string, string>> GetAllAsync()
    {
        await using var conn = await db.OpenConnectionAsync();
        var rows = await conn.QueryAsync<(string Key, string Value)>("SELECT key, value FROM settings ORDER BY key");
        return rows.ToDictionary(r => r.Key, r => r.Value);
    }

    public static async Task<int> GetIntAsync(NpgsqlConnection conn, string key, NpgsqlTransaction? tx = null) =>
        await conn.ExecuteScalarAsync<int>("SELECT value::int FROM settings WHERE key = @key", new { key }, tx);

    public async Task UpdateAsync(SettingUpdate update)
    {
        if (!Editable.Contains(update.Key))
            throw AppException.BadRequest($"Setting '{update.Key}' can't be changed here.");
        if (!int.TryParse(update.Value, out var number) || number < 0)
            throw AppException.BadRequest("The value must be a whole number, 0 or more.");
        if (update.Key == "unpaid_months_to_disconnect" && number < 1)
            throw AppException.BadRequest("The disconnection rule needs at least 1 month.");

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var old = await conn.ExecuteScalarAsync<string>(
            "SELECT value FROM settings WHERE key = @Key FOR UPDATE", new { update.Key }, tx);

        if (update.Key == "next_receipt_no")
        {
            var highest = await conn.ExecuteScalarAsync<int>(
                "SELECT COALESCE(max(receipt_no), 0) FROM payments", transaction: tx);
            if (number <= highest)
                throw AppException.BadRequest($"Receipt numbers must continue after {highest}.");
        }

        await conn.ExecuteAsync(
            "UPDATE settings SET value = @Value, changed_at = now(), changed_by = @Id WHERE key = @Key",
            new { update.Key, Value = number.ToString(), me.Id }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "update", "settings", update.Key,
            new { value = old }, new { value = number.ToString() });
        await tx.CommitAsync();
    }

    /// <summary>Takes the next receipt number. Safe when two members save at the same moment.</summary>
    public static async Task<int> NextReceiptNoAsync(NpgsqlConnection conn, NpgsqlTransaction tx) =>
        await conn.ExecuteScalarAsync<int>(
            """
            UPDATE settings SET value = (value::int + 1)::text
            WHERE key = 'next_receipt_no'
            RETURNING value::int - 1
            """, transaction: tx);
}

/// <summary>Billing months: opening (which fixes the rate) and closing.</summary>
public class PeriodService(NpgsqlDataSource db, CurrentUser me, AuditService audit)
{
    private const string PeriodSelect =
        """
        SELECT bp.period, bp.rate_per_unit, bp.bill_due_date, bp.opened_at, bp.closed_at,
               (SELECT count(*) FROM taps WHERE status = 'connected' AND deleted_at IS NULL)::int AS taps_total,
               (SELECT count(*) FROM meter_readings r JOIN taps x ON x.tap_id = r.tap_id AND x.deleted_at IS NULL
                 WHERE r.period = bp.period)::int
             + (SELECT count(*) FROM reading_skips s JOIN taps y ON y.tap_id = s.tap_id AND y.deleted_at IS NULL
                 WHERE s.period = bp.period)::int AS taps_read
        FROM billing_periods bp
        """;

    public async Task<IEnumerable<PeriodRow>> ListAsync()
    {
        await using var conn = await db.OpenConnectionAsync();
        return await conn.QueryAsync<PeriodRow>(PeriodSelect + " ORDER BY bp.period DESC LIMIT 24");
    }

    /// <summary>The month currently open for readings, or null.</summary>
    public static Task<string?> OpenPeriodAsync(NpgsqlConnection conn, NpgsqlTransaction? tx = null) =>
        conn.ExecuteScalarAsync<string?>(
            "SELECT period FROM billing_periods WHERE closed_at IS NULL ORDER BY period DESC LIMIT 1",
            transaction: tx);

    public async Task<PeriodRow> OpenAsync(OpenPeriodRequest req)
    {
        var period = PeriodText.Validate(req.Period);
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var stillOpen = await OpenPeriodAsync(conn, tx);
        if (stillOpen is not null)
            throw AppException.Conflict($"Close {PeriodText.Long(stillOpen)} before opening a new month.");
        var latest = await conn.ExecuteScalarAsync<string?>(
            "SELECT max(period) FROM billing_periods", transaction: tx);
        if (latest is not null && string.CompareOrdinal(period, latest) <= 0)
            throw AppException.BadRequest($"The new month must come after {PeriodText.Long(latest)}.");

        // The rate is copied from settings now, so a later rate change never alters this month's bills.
        // Bills are due a set number of days after the end of the month.
        await conn.ExecuteAsync(
            """
            INSERT INTO billing_periods (period, rate_per_unit, bill_due_date)
            SELECT @period,
                   (SELECT value::numeric FROM settings WHERE key = 'water_rate_per_unit'),
                   (date_trunc('month', to_date(@period || '-01', 'YYYY-MM-DD')) + interval '1 month - 1 day')::date
                     + (SELECT value::int FROM settings WHERE key = 'days_until_overdue')
            """, new { period }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "insert", "billing_periods", period, null, new { opened = period });
        await tx.CommitAsync();

        return await conn.QuerySingleAsync<PeriodRow>(PeriodSelect + " WHERE bp.period = @period", new { period });
    }

    /// <summary>
    /// Opens a closed month again, so late readings and bills can be entered (for example when a month was
    /// closed by mistake). Only one month may be open at a time, and no later month may already have readings.
    /// </summary>
    public async Task ReopenAsync(string period)
    {
        period = PeriodText.Validate(period);
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var stillOpen = await OpenPeriodAsync(conn, tx);
        if (stillOpen is not null)
            throw AppException.Conflict($"Close {PeriodText.Long(stillOpen)} first. Only one month can be open at a time.");

        var closedAt = await conn.ExecuteScalarAsync<DateTime?>(
            "SELECT closed_at FROM billing_periods WHERE period = @period", new { period }, tx);
        if (closedAt is null)
            throw AppException.NotFound("That month does not exist or is not closed.");

        var laterReadings = await conn.ExecuteScalarAsync<int>(
            """
            SELECT (SELECT count(*) FROM meter_readings WHERE period > @period)
                 + (SELECT count(*) FROM reading_skips WHERE period > @period)
            """, new { period }, tx);
        if (laterReadings > 0)
            throw AppException.Conflict("A later month already has readings, so this month cannot be reopened. Readings must follow the order of the months.");

        await conn.ExecuteAsync("UPDATE billing_periods SET closed_at = NULL WHERE period = @period", new { period }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "update", "billing_periods", period, null, new { reopened = period });
        await tx.CommitAsync();
    }

    /// <summary>Closes a month. Without force, refuses while connected taps are still unread.</summary>
    public async Task CloseAsync(string period, bool force)
    {
        period = PeriodText.Validate(period);
        await using var conn = await db.OpenConnectionAsync();
        var unread = await conn.ExecuteScalarAsync<int>(
            """
            SELECT count(*)::int FROM taps t
            WHERE t.status = 'connected' AND t.deleted_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM meter_readings r WHERE r.tap_id = t.tap_id AND r.period = @period)
              AND NOT EXISTS (SELECT 1 FROM reading_skips s WHERE s.tap_id = t.tap_id AND s.period = @period)
            """, new { period });
        if (unread > 0 && !force)
            throw AppException.Conflict($"{unread} connected taps have no reading or 'not read' note yet.");

        var closed = await conn.ExecuteAsync(
            "UPDATE billing_periods SET closed_at = now() WHERE period = @period AND closed_at IS NULL",
            new { period });
        if (closed == 0) throw AppException.NotFound("That month is not open.");
        await audit.WriteAsync(conn, null, me.Id, "update", "billing_periods", period, null,
            new { closed = period, unreadAtClose = unread });
    }
}
