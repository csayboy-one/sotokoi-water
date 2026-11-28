using Dapper;
using Npgsql;
using Sotokoi.Api.Infrastructure;
using Sotokoi.Api.Models;

namespace Sotokoi.Api.Services;

/// <summary>Finding taps and showing a tap's full history.</summary>
public class TapService(NpgsqlDataSource db, CurrentUser me)
{
    public const string BillSelect =
        """
        SELECT b.bill_id, b.reading_id, b.tap_id, b.period, r.previous_reading, r.current_reading, b.units, b.rate,
               b.amount, vb.amount_paid, vb.balance, b.due_date, vb.payment_status,
               u.full_name AS read_by, r.read_at
        FROM bills b
        JOIN meter_readings r ON r.reading_id = b.reading_id
        JOIN v_bill_balance vb ON vb.bill_id = b.bill_id
        JOIN users u ON u.user_id = r.read_by
        """;

    public const string PaymentSelect =
        """
        SELECT p.payment_id, p.receipt_no, p.tap_id, p.payment_type, p.amount, p.paid_on, p.method,
               p.reference, u.full_name || ' (' || u.member_code || ')' AS received_by, p.reverses_payment_id,
               EXISTS (SELECT 1 FROM payments x WHERE x.reverses_payment_id = p.payment_id) AS reversed
        FROM payments p
        JOIN users u ON u.user_id = p.received_by
        """;

    /// <summary>
    /// Search by tap ID, compound no. or name, household head or phone.
    /// status: connected, payment_due, overdue, due_for_disconnection, disconnected,
    /// reconnection_fee_paid, or "owing" (anything with a balance).
    /// </summary>
    public async Task<IEnumerable<TapRegisterRow>> SearchAsync(string? search, string? kabilo, string? status)
    {
        await using var conn = await db.OpenConnectionAsync();
        var scope = await KabiloScope.LoadAsync(conn, me);
        search = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        return await conn.QueryAsync<TapRegisterRow>(
            """
            SELECT * FROM v_tap_register
            WHERE (@search::text IS NULL
                   OR tap_number ILIKE @like OR compound_no ILIKE @like OR compound_name ILIKE @like
                   OR household_name ILIKE @like OR phone ILIKE @like)
              AND (@kabilo::text IS NULL OR kabilo = @kabilo)
              AND (@all OR kabilo = ANY(@names))
              AND (@status::text IS NULL
                   OR (@status = 'owing' AND total_balance > 0)
                   OR connection_status = @status)
            ORDER BY kabilo, compound_no, tap_number
            LIMIT 300
            """,
            new
            {
                search, like = $"%{search}%", kabilo, status,
                all = scope.All, names = scope.All ? new[] { "*" } : scope.Names
            });
    }

    /// <summary>Throws unless the tap exists and the current user may work in its Kabilo.</summary>
    public async Task<TapRegisterRow> GetCheckedAsync(NpgsqlConnection conn, string tapId, NpgsqlTransaction? tx = null)
    {
        var row = await conn.QuerySingleOrDefaultAsync<TapRegisterRow>(
            "SELECT * FROM v_tap_register WHERE tap_number = @tapId", new { tapId }, tx)
            ?? throw AppException.NotFound($"Tap {tapId} not found.");
        var scope = await KabiloScope.LoadAsync(conn, me);
        if (!scope.Allows(row.Kabilo))
            throw AppException.Forbidden($"You are not assigned to {row.Kabilo}.");
        return row;
    }

    public async Task<TapProfile> ProfileAsync(string tapId)
    {
        await using var conn = await db.OpenConnectionAsync();
        var profile = new TapProfile { Summary = await GetCheckedAsync(conn, tapId) };

        var extra = await conn.QuerySingleAsync<(string? Email, decimal OpeningBalance, decimal OpeningBalancePaid, string? MeterSerial, int HouseholdId, int CompoundId)>(
            """
            SELECT h.email, t.opening_balance, t.opening_balance_paid,
                   (SELECT m.serial_no FROM meters m WHERE m.tap_id = t.tap_id AND m.removed_on IS NULL),
                   h.household_id, h.compound_id
            FROM taps t JOIN households h ON h.household_id = t.household_id
            WHERE t.tap_id = @tapId
            """, new { tapId });
        (profile.Email, profile.OpeningBalance, profile.OpeningBalancePaid, profile.MeterSerial,
            profile.HouseholdId, profile.CompoundId) = extra;

        profile.Bills = (await conn.QueryAsync<BillRow>(
            BillSelect + " WHERE b.tap_id = @tapId ORDER BY b.period DESC", new { tapId })).ToList();
        profile.Payments = (await conn.QueryAsync<PaymentRow>(
            PaymentSelect + " WHERE p.tap_id = @tapId ORDER BY p.paid_on DESC, p.payment_id DESC", new { tapId })).ToList();
        // A member's login ID is private: only the administrator sees it next to a collector's name
        if (!me.IsAdmin)
            foreach (var p in profile.Payments)
                p.ReceivedBy = System.Text.RegularExpressions.Regex.Replace(p.ReceivedBy ?? "", @"\s*\(M-[A-Z0-9]+\)$", "");
        profile.Events = (await conn.QueryAsync<EventRow>(
            """
            SELECT 'disconnected' AS kind, d.disconnected_on AS on_date, 'Owed D' || d.outstanding || ' · ' || d.reason AS detail,
                   u.full_name AS recorded_by
            FROM disconnections d JOIN users u ON u.user_id = d.recorded_by WHERE d.tap_id = @tapId
            UNION ALL
            SELECT 'reconnected', rc.reconnected_on, 'Reading at reconnection ' || COALESCE(rc.reading_at_reconnection::text, '-'),
                   u.full_name
            FROM reconnections rc JOIN disconnections d ON d.disconnection_id = rc.disconnection_id
            JOIN users u ON u.user_id = rc.recorded_by WHERE d.tap_id = @tapId
            UNION ALL
            SELECT 'transferred', tt.transfer_date, 'From ' || hf.head_name || ' to ' || ht.head_name, u.full_name
            FROM tap_transfers tt
            JOIN households hf ON hf.household_id = tt.from_household_id
            JOIN households ht ON ht.household_id = tt.to_household_id
            LEFT JOIN users u ON u.user_id = tt.recorded_by WHERE tt.tap_id = @tapId
            UNION ALL
            SELECT 'meter_replaced', m.removed_on, 'Final reading ' || m.final_reading || COALESCE(' · ' || m.removal_reason, ''), ''
            FROM meters m WHERE m.tap_id = @tapId AND m.removed_on IS NOT NULL
            ORDER BY 2 DESC
            """, new { tapId })).ToList();
        return profile;
    }
}

/// <summary>Monthly meter readings: the only number a member types is the current reading.</summary>
public class ReadingService(NpgsqlDataSource db, CurrentUser me, AuditService audit, TapService taps)
{
    /// <summary>What the reading screen needs before the member types anything.</summary>
    public async Task<NextReadingInfo> NextAsync(string tapId)
    {
        await using var conn = await db.OpenConnectionAsync();
        var tap = await taps.GetCheckedAsync(conn, tapId);
        var period = await PeriodService.OpenPeriodAsync(conn)
            ?? throw AppException.Conflict("No billing month is open. Ask the administrator to open one.");

        var info = await conn.QuerySingleOrDefaultAsync<NextReadingInfo>(
            """
            SELECT v.tap_id, v.meter_id, v.previous_reading,
                   (SELECT rate_per_unit FROM billing_periods WHERE period = @period) AS rate,
                   EXISTS (SELECT 1 FROM meter_readings r WHERE r.tap_id = v.tap_id AND r.period = @period) AS already_read
            FROM v_next_previous_reading v WHERE v.tap_id = @tapId
            """, new { tapId, period }) ?? throw AppException.Conflict("This tap has no active meter.");

        info.HouseholdName = tap.HouseholdName;
        info.CompoundNo = tap.CompoundNo;
        info.CompoundName = tap.CompoundName;
        info.Kabilo = tap.Kabilo;
        info.ConnectionStatus = tap.ConnectionStatus;
        return info;
    }

    /// <summary>The month's reading round: which taps are done and which are left.</summary>
    public async Task<IEnumerable<ReadingListRow>> ListAsync(string? kabilo)
    {
        await using var conn = await db.OpenConnectionAsync();
        var period = await PeriodService.OpenPeriodAsync(conn)
            ?? throw AppException.Conflict("No billing month is open.");
        var scope = await KabiloScope.LoadAsync(conn, me);
        return await conn.QueryAsync<ReadingListRow>(
            """
            SELECT v.tap_number AS tap_id, v.household_name, v.compound_no, v.compound_name, v.kabilo,
                   v.connection_status,
                   EXISTS (SELECT 1 FROM meter_readings r WHERE r.tap_id = v.tap_number AND r.period = @period) AS read,
                   EXISTS (SELECT 1 FROM reading_skips s WHERE s.tap_id = v.tap_number AND s.period = @period) AS skipped
            FROM v_tap_register v
            JOIN taps t ON t.tap_id = v.tap_number
            WHERE t.status = 'connected'
              AND (@kabilo::text IS NULL OR v.kabilo = @kabilo)
              AND (@all OR v.kabilo = ANY(@names))
            ORDER BY read, skipped, v.kabilo, v.compound_no, v.tap_number
            """, new { period, kabilo, all = scope.All, names = scope.All ? new[] { "*" } : scope.Names });
    }

    /// <summary>Saves the reading. The database trigger creates the bill at once.</summary>
    public async Task<BillRow> CreateAsync(NewReadingRequest req)
    {
        if (req.CurrentReading < 0) throw AppException.BadRequest("Reading can't be negative.");
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var tap = await taps.GetCheckedAsync(conn, req.TapId, tx);
        if (tap.ConnectionStatus is "disconnected" or "reconnection_fee_paid")
            throw AppException.BadRequest("This tap is disconnected, so it is not billed.");

        var open = await PeriodService.OpenPeriodAsync(conn, tx);
        if (open != req.Period)
            throw AppException.BadRequest(open is null ? "No billing month is open." : $"Readings now go into {PeriodText.Long(open)}.");

        var meter = await conn.QuerySingleOrDefaultAsync<(int MeterId, int PreviousReading)>(
            "SELECT meter_id, previous_reading FROM v_next_previous_reading WHERE tap_id = @TapId",
            new { req.TapId }, tx);
        if (meter.MeterId == 0) throw AppException.Conflict("This tap has no active meter.");
        if (req.CurrentReading < meter.PreviousReading)
            throw AppException.BadRequest(
                $"Current meter reading ({req.CurrentReading}) is lower than the previous reading ({meter.PreviousReading}). " +
                "Please check the physical meter and confirm the reading.");

        var exists = await conn.ExecuteScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM meter_readings WHERE tap_id = @TapId AND period = @Period)", req, tx);
        if (exists) throw AppException.Conflict($"Tap {req.TapId} already has a reading for {PeriodText.Long(req.Period)}.");

        var readingId = await conn.ExecuteScalarAsync<int>(
            """
            INSERT INTO meter_readings (tap_id, meter_id, period, previous_reading, current_reading, read_by, note)
            VALUES (@TapId, @MeterId, @Period, @PreviousReading, @CurrentReading, @Id, @Note)
            RETURNING reading_id
            """, new { req.TapId, meter.MeterId, req.Period, meter.PreviousReading, req.CurrentReading, me.Id, req.Note }, tx);
        await conn.ExecuteAsync("DELETE FROM reading_skips WHERE tap_id = @TapId AND period = @Period", req, tx);
        await audit.WriteAsync(conn, tx, me.Id, "insert", "meter_readings", readingId.ToString(), null,
            new { req.TapId, req.Period, meter.PreviousReading, req.CurrentReading });

        var bill = await conn.QuerySingleAsync<BillRow>(TapService.BillSelect + " WHERE b.reading_id = @readingId",
            new { readingId }, tx);
        await tx.CommitAsync();
        return bill;
    }

    /// <summary>Admin correction of the latest reading of a tap. The bill is recalculated.</summary>
    public async Task<BillRow> CorrectAsync(int readingId, CorrectReadingRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Reason)) throw AppException.BadRequest("Give a reason for the correction.");
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var old = await conn.QuerySingleOrDefaultAsync<(string TapId, int MeterId, int PreviousReading, int CurrentReading, string Period)>(
            """
            SELECT tap_id, meter_id, previous_reading, current_reading, period
            FROM meter_readings WHERE reading_id = @readingId FOR UPDATE
            """, new { readingId }, tx);
        if (old.TapId is null) throw AppException.NotFound("Reading not found.");

        var isLatest = await conn.ExecuteScalarAsync<bool>(
            "SELECT NOT EXISTS (SELECT 1 FROM meter_readings WHERE meter_id = @MeterId AND period > @Period)",
            new { old.MeterId, old.Period }, tx);
        if (!isLatest) throw AppException.Conflict("Only the most recent reading of a tap can be corrected.");
        if (req.CurrentReading < old.PreviousReading)
            throw AppException.BadRequest($"The corrected reading can't be below the previous reading ({old.PreviousReading}).");

        await conn.ExecuteAsync("UPDATE meter_readings SET current_reading = @CurrentReading WHERE reading_id = @readingId",
            new { req.CurrentReading, readingId }, tx);
        await conn.ExecuteAsync(
            "UPDATE bills SET units = @units WHERE reading_id = @readingId",
            new { units = req.CurrentReading - old.PreviousReading, readingId }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "correct", "meter_readings", readingId.ToString(),
            new { old.CurrentReading }, new { req.CurrentReading, req.Reason });

        var bill = await conn.QuerySingleAsync<BillRow>(TapService.BillSelect + " WHERE b.reading_id = @readingId",
            new { readingId }, tx);
        await tx.CommitAsync();
        return bill;
    }

    /// <summary>Same as CorrectAsync, starting from the bill the member was looking at.</summary>
    public async Task<BillRow> CorrectByBillAsync(int billId, CorrectReadingRequest req)
    {
        await using var conn = await db.OpenConnectionAsync();
        var readingId = await conn.ExecuteScalarAsync<int?>(
            "SELECT reading_id FROM bills WHERE bill_id = @billId", new { billId })
            ?? throw AppException.NotFound("Bill not found.");
        return await CorrectAsync(readingId, req);
    }

    /// <summary>Marks a meter "not read" this month. No bill; next month's units cover both months.</summary>
    public async Task SkipAsync(SkipReadingRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Reason)) throw AppException.BadRequest("Give a reason, e.g. compound locked.");
        await using var conn = await db.OpenConnectionAsync();
        await taps.GetCheckedAsync(conn, req.TapId);
        await conn.ExecuteAsync(
            """
            INSERT INTO reading_skips (tap_id, period, reason, recorded_by)
            VALUES (@TapId, @Period, @Reason, @Id)
            ON CONFLICT (tap_id, period) DO UPDATE SET reason = EXCLUDED.reason, recorded_by = EXCLUDED.recorded_by
            """, new { req.TapId, req.Period, req.Reason, me.Id });
        await audit.WriteAsync(conn, null, me.Id, "skip", "reading_skips", req.TapId, null, req);
    }
}
