using System.Text.Json;
using Dapper;
using Npgsql;
using Sotokoi.Api.Infrastructure;
using Sotokoi.Api.Models;

namespace Sotokoi.Api.Services;

/// <summary>
/// Deleting records, with a written reason, and listing and restoring what was deleted. Administrator only.
///
/// Compounds, households and taps are never physically removed: they are hidden (deleted_at) and a
/// row in deleted_records says who, when and why. Deleting a household or compound hides everything
/// under it; restoring brings back exactly what that deletion hid.
/// A meter reading is removed with its bill and saved in the record so it can be put back.
/// A user is deactivated. Payments are cancelled by reversal (PaymentService) and shown in the same list.
/// </summary>
public class DeletionService(NpgsqlDataSource db, CurrentUser me, AuditService audit)
{
    private const int MinReasonLength = 10;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static string CheckReason(string? reason)
    {
        var r = (reason ?? "").Trim();
        if (r.Length < MinReasonLength)
            throw AppException.BadRequest($"Write the reason for deleting this record (at least {MinReasonLength} characters).");
        if (r.Length > 500) throw AppException.BadRequest("The reason can be at most 500 characters.");
        return r;
    }

    // ------------------------------------------------------------------
    // What will be deleted (shown in the confirmation box before the reason)
    // ------------------------------------------------------------------
    public async Task<DeletePreview> PreviewAsync(string type, string reference)
    {
        await using var conn = await db.OpenConnectionAsync();
        return await BuildPreviewAsync(conn, null, type, reference);
    }

    private async Task<DeletePreview> BuildPreviewAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string type, string reference)
    {
        var p = new DeletePreview { Type = type, Reference = reference };
        switch (type)
        {
            case "tap":
                p.Label = await conn.ExecuteScalarAsync<string?>(
                    """
                    SELECT 'Tap ' || t.tap_id || ' · ' || h.head_name || ' · ' || c.compound_no || ' ' || c.compound_name
                    FROM taps t
                    JOIN households h ON h.household_id = t.household_id
                    JOIN compounds c ON c.compound_id = h.compound_id
                    WHERE t.tap_id = @reference AND t.deleted_at IS NULL
                    """, new { reference }, tx) ?? throw AppException.NotFound("Tap not found, or already deleted.");
                p.Taps = 1;
                p.Owed = await conn.ExecuteScalarAsync<decimal>(
                    "SELECT COALESCE(sum(total_balance), 0) FROM v_tap_register WHERE tap_number = @reference",
                    new { reference }, tx);
                break;

            case "household":
                var household = await conn.QuerySingleOrDefaultAsync<(int HouseholdId, string Label)>(
                    """
                    SELECT household_id, 'Household ' || household_no || ' · ' || head_name
                    FROM households WHERE household_no = @reference AND deleted_at IS NULL
                    """, new { reference }, tx);
                if (household.Label is null) throw AppException.NotFound("Household not found, or already deleted.");
                p.Label = household.Label;
                p.Taps = await conn.ExecuteScalarAsync<int>(
                    "SELECT count(*)::int FROM taps WHERE household_id = @HouseholdId AND deleted_at IS NULL",
                    new { household.HouseholdId }, tx);
                p.Owed = await conn.ExecuteScalarAsync<decimal>(
                    "SELECT COALESCE(sum(total_balance), 0) FROM v_tap_register WHERE household_no = @reference",
                    new { reference }, tx);
                break;

            case "compound":
                var compound = await conn.QuerySingleOrDefaultAsync<(int CompoundId, string Label)>(
                    """
                    SELECT compound_id, 'Compound ' || compound_no || ' · ' || compound_name
                    FROM compounds WHERE compound_no = @reference AND deleted_at IS NULL
                    """, new { reference }, tx);
                if (compound.Label is null) throw AppException.NotFound("Compound not found, or already deleted.");
                p.Label = compound.Label;
                p.Households = await conn.ExecuteScalarAsync<int>(
                    "SELECT count(*)::int FROM households WHERE compound_id = @CompoundId AND deleted_at IS NULL",
                    new { compound.CompoundId }, tx);
                p.Taps = await conn.ExecuteScalarAsync<int>(
                    """
                    SELECT count(*)::int FROM taps t JOIN households h ON h.household_id = t.household_id
                    WHERE h.compound_id = @CompoundId AND t.deleted_at IS NULL
                    """, new { compound.CompoundId }, tx);
                p.Owed = await conn.ExecuteScalarAsync<decimal>(
                    "SELECT COALESCE(sum(total_balance), 0) FROM v_tap_register WHERE compound_no = @reference",
                    new { reference }, tx);
                break;

            case "reading":
                if (!int.TryParse(reference, out var readingId)) throw AppException.BadRequest("Unknown reading.");
                var reading = await conn.QuerySingleOrDefaultAsync<(string TapId, string Period, int Previous, int Current, int MeterId)>(
                    """
                    SELECT tap_id, period, previous_reading, current_reading, meter_id
                    FROM meter_readings WHERE reading_id = @readingId
                    """, new { readingId }, tx);
                if (reading.TapId is null) throw AppException.NotFound("Reading not found, or already deleted.");
                p.Label = $"Reading {reading.Period} · {reading.TapId} · {reading.Previous} → {reading.Current}";
                p.Taps = 1;
                var later = await conn.ExecuteScalarAsync<bool>(
                    "SELECT EXISTS (SELECT 1 FROM meter_readings WHERE meter_id = @MeterId AND period > @Period)",
                    new { reading.MeterId, reading.Period }, tx);
                var paid = await conn.ExecuteScalarAsync<bool>(
                    """
                    SELECT EXISTS (SELECT 1 FROM payment_allocations pa JOIN bills b ON b.bill_id = pa.bill_id
                                   WHERE b.reading_id = @readingId)
                    """, new { readingId }, tx);
                if (later) p.Blocked = "Only the most recent reading of a tap can be deleted.";
                else if (paid) p.Blocked = "Payments are recorded against this bill (even if reversed). Correct the reading instead of deleting it.";
                break;

            case "user":
                if (!int.TryParse(reference, out var userId)) throw AppException.BadRequest("Unknown user.");
                var user = await conn.QuerySingleOrDefaultAsync<(string FullName, string Role)>(
                    "SELECT full_name, role FROM users WHERE user_id = @userId AND active", new { userId }, tx);
                if (user.FullName is null) throw AppException.NotFound("User not found, or already removed.");
                p.Label = $"User {user.FullName} ({user.Role})";
                if (userId == me.Id) p.Blocked = "You can't remove your own account.";
                else if (user.Role == "admin")
                {
                    var others = await conn.ExecuteScalarAsync<int>(
                        "SELECT count(*)::int FROM users WHERE role = 'admin' AND active AND user_id <> @userId",
                        new { userId }, tx);
                    if (others == 0) p.Blocked = "This is the only administrator. Make someone else an administrator first.";
                }
                break;

            default:
                throw AppException.BadRequest("Unknown record type.");
        }
        return p;
    }

    // ------------------------------------------------------------------
    // Delete
    // ------------------------------------------------------------------
    private class ReadingSnapshot
    {
        public string TapId { get; set; } = "";
        public int MeterId { get; set; }
        public string Period { get; set; } = "";
        public int PreviousReading { get; set; }
        public int CurrentReading { get; set; }
        public DateTime ReadAt { get; set; }
        public int ReadBy { get; set; }
        public string? Note { get; set; }
    }

    public async Task<int> DeleteAsync(DeleteRequest req)
    {
        var reason = CheckReason(req.Reason);
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var preview = await BuildPreviewAsync(conn, tx, req.Type, req.Reference);
        if (preview.Blocked is not null) throw AppException.Conflict(preview.Blocked);

        object detail = new { preview.Households, preview.Taps, preview.Owed };
        ReadingSnapshot? snapshot = null;
        if (req.Type == "reading")
        {
            snapshot = await conn.QuerySingleAsync<ReadingSnapshot>(
                """
                SELECT tap_id, meter_id, period, previous_reading, current_reading, read_at, read_by, note
                FROM meter_readings WHERE reading_id = @readingId
                """, new { readingId = int.Parse(req.Reference) }, tx);
            detail = new { snapshot };
        }

        var deletedId = await conn.ExecuteScalarAsync<int>(
            """
            INSERT INTO deleted_records (record_type, record_ref, label, reason, detail, restorable, deleted_by)
            VALUES (@Type, @Reference, @Label, @reason, CAST(@detail AS jsonb), TRUE, @Id)
            RETURNING deleted_id
            """,
            new { preview.Type, preview.Reference, preview.Label, reason, detail = JsonSerializer.Serialize(detail, Json), me.Id }, tx);

        switch (req.Type)
        {
            case "tap":
                await conn.ExecuteAsync(
                    "UPDATE taps SET deleted_at = now(), deleted_record_id = @deletedId WHERE tap_id = @Reference AND deleted_at IS NULL",
                    new { deletedId, req.Reference }, tx);
                break;

            case "household":
                await conn.ExecuteAsync(
                    """
                    UPDATE taps SET deleted_at = now(), deleted_record_id = @deletedId
                    WHERE deleted_at IS NULL
                      AND household_id = (SELECT household_id FROM households WHERE household_no = @Reference)
                    """, new { deletedId, req.Reference }, tx);
                await conn.ExecuteAsync(
                    "UPDATE households SET deleted_at = now(), deleted_record_id = @deletedId WHERE household_no = @Reference",
                    new { deletedId, req.Reference }, tx);
                break;

            case "compound":
                await conn.ExecuteAsync(
                    """
                    UPDATE taps SET deleted_at = now(), deleted_record_id = @deletedId
                    WHERE deleted_at IS NULL
                      AND household_id IN (SELECT h.household_id FROM households h
                                           JOIN compounds c ON c.compound_id = h.compound_id
                                           WHERE c.compound_no = @Reference)
                    """, new { deletedId, req.Reference }, tx);
                await conn.ExecuteAsync(
                    """
                    UPDATE households SET deleted_at = now(), deleted_record_id = @deletedId
                    WHERE deleted_at IS NULL
                      AND compound_id = (SELECT compound_id FROM compounds WHERE compound_no = @Reference)
                    """, new { deletedId, req.Reference }, tx);
                await conn.ExecuteAsync(
                    "UPDATE compounds SET deleted_at = now(), deleted_record_id = @deletedId WHERE compound_no = @Reference",
                    new { deletedId, req.Reference }, tx);
                break;

            case "reading":
                var readingId = int.Parse(req.Reference);
                // the bill goes with the reading; the log of messages sent about it stays, without the link
                await conn.ExecuteAsync(
                    "UPDATE messages SET bill_id = NULL WHERE bill_id IN (SELECT bill_id FROM bills WHERE reading_id = @readingId)",
                    new { readingId }, tx);
                await conn.ExecuteAsync("DELETE FROM bills WHERE reading_id = @readingId", new { readingId }, tx);
                await conn.ExecuteAsync("DELETE FROM meter_readings WHERE reading_id = @readingId", new { readingId }, tx);
                break;

            case "user":
                await conn.ExecuteAsync("UPDATE users SET active = FALSE WHERE user_id = @userId",
                    new { userId = int.Parse(req.Reference) }, tx);
                break;
        }

        await audit.WriteAsync(conn, tx, me.Id, "delete", req.Type, req.Reference, preview, new { deletedId, reason });
        await tx.CommitAsync();
        return deletedId;
    }

    // ------------------------------------------------------------------
    // The "Deleted records" list
    // ------------------------------------------------------------------
    public async Task<IEnumerable<DeletedRecordRow>> ListAsync(string? type, bool includeRestored)
    {
        await using var conn = await db.OpenConnectionAsync();
        return await conn.QueryAsync<DeletedRecordRow>(
            """
            SELECT d.deleted_id, d.record_type, d.record_ref, d.label, d.reason,
                   du.full_name AS deleted_by, d.deleted_at, d.restorable,
                   d.restored_at, ru.full_name AS restored_by
            FROM deleted_records d
            JOIN users du ON du.user_id = d.deleted_by
            LEFT JOIN users ru ON ru.user_id = d.restored_by
            WHERE (@type::text IS NULL OR d.record_type = @type)
              AND (@includeRestored OR d.restored_at IS NULL)
            ORDER BY d.deleted_at DESC, d.deleted_id DESC
            LIMIT 500
            """, new { type = string.IsNullOrWhiteSpace(type) ? null : type, includeRestored });
    }

    // ------------------------------------------------------------------
    // Restore
    // ------------------------------------------------------------------
    public async Task RestoreAsync(int deletedId)
    {
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var rec = await conn.QuerySingleOrDefaultAsync<(string RecordType, string RecordRef, bool Restorable, DateTime? RestoredAt, string? Detail)>(
            """
            SELECT record_type, record_ref, restorable, restored_at, detail::text
            FROM deleted_records WHERE deleted_id = @deletedId FOR UPDATE
            """, new { deletedId }, tx);
        if (rec.RecordType is null) throw AppException.NotFound("Deleted record not found.");
        if (!rec.Restorable)
            throw AppException.Conflict("This cannot be restored. A cancelled payment is replaced by recording a new payment.");
        if (rec.RestoredAt is not null) throw AppException.Conflict("This record has already been restored.");

        switch (rec.RecordType)
        {
            case "tap":
                if (await conn.ExecuteScalarAsync<bool>(
                    """
                    SELECT (h.deleted_at IS NOT NULL OR c.deleted_at IS NOT NULL)
                    FROM taps t JOIN households h ON h.household_id = t.household_id
                    JOIN compounds c ON c.compound_id = h.compound_id WHERE t.tap_id = @RecordRef
                    """, new { rec.RecordRef }, tx))
                    throw AppException.Conflict("Restore its household or compound first.");
                await conn.ExecuteAsync(
                    "UPDATE taps SET deleted_at = NULL, deleted_record_id = NULL WHERE deleted_record_id = @deletedId",
                    new { deletedId }, tx);
                break;

            case "household":
                if (await conn.ExecuteScalarAsync<bool>(
                    """
                    SELECT c.deleted_at IS NOT NULL FROM households h
                    JOIN compounds c ON c.compound_id = h.compound_id WHERE h.household_no = @RecordRef
                    """, new { rec.RecordRef }, tx))
                    throw AppException.Conflict("Restore its compound first.");
                await conn.ExecuteAsync(
                    "UPDATE taps SET deleted_at = NULL, deleted_record_id = NULL WHERE deleted_record_id = @deletedId",
                    new { deletedId }, tx);
                await conn.ExecuteAsync(
                    "UPDATE households SET deleted_at = NULL, deleted_record_id = NULL WHERE deleted_record_id = @deletedId",
                    new { deletedId }, tx);
                break;

            case "compound":
                await conn.ExecuteAsync(
                    "UPDATE taps SET deleted_at = NULL, deleted_record_id = NULL WHERE deleted_record_id = @deletedId",
                    new { deletedId }, tx);
                await conn.ExecuteAsync(
                    "UPDATE households SET deleted_at = NULL, deleted_record_id = NULL WHERE deleted_record_id = @deletedId",
                    new { deletedId }, tx);
                await conn.ExecuteAsync(
                    "UPDATE compounds SET deleted_at = NULL, deleted_record_id = NULL WHERE deleted_record_id = @deletedId",
                    new { deletedId }, tx);
                break;

            case "reading":
                await RestoreReadingAsync(conn, tx, rec.Detail);
                break;

            case "user":
                await conn.ExecuteAsync("UPDATE users SET active = TRUE WHERE user_id = @userId",
                    new { userId = int.Parse(rec.RecordRef) }, tx);
                break;

            default:
                throw AppException.BadRequest("This kind of record cannot be restored.");
        }

        await conn.ExecuteAsync(
            "UPDATE deleted_records SET restored_at = now(), restored_by = @Id WHERE deleted_id = @deletedId",
            new { me.Id, deletedId }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "restore", rec.RecordType, rec.RecordRef, null, new { deletedId });
        await tx.CommitAsync();
    }

    private static async Task RestoreReadingAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string? detail)
    {
        var snapshot = JsonSerializer.Deserialize<SnapshotWrapper>(detail ?? "{}", Json)?.Snapshot
            ?? throw AppException.Conflict("The saved reading is missing, so it cannot be restored.");

        var stillLive = await conn.ExecuteScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM v_tap_register WHERE tap_number = @TapId)", new { snapshot.TapId }, tx);
        if (!stillLive) throw AppException.Conflict("Restore the tap first.");

        var taken = await conn.ExecuteScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM meter_readings WHERE tap_id = @TapId AND period = @Period)",
            new { snapshot.TapId, snapshot.Period }, tx);
        if (taken) throw AppException.Conflict("This tap already has a reading for that month. Correct that one instead.");

        var meterActive = await conn.ExecuteScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM meters WHERE meter_id = @MeterId AND removed_on IS NULL)",
            new { snapshot.MeterId }, tx);
        var expectedPrevious = await conn.ExecuteScalarAsync<int?>(
            "SELECT previous_reading FROM v_next_previous_reading WHERE tap_id = @TapId", new { snapshot.TapId }, tx);
        if (!meterActive || expectedPrevious != snapshot.PreviousReading)
            throw AppException.Conflict("The meter history has changed since this reading was deleted. Enter the reading again instead.");

        await conn.ExecuteAsync(
            """
            INSERT INTO meter_readings (tap_id, meter_id, period, previous_reading, current_reading, read_at, read_by, note)
            VALUES (@TapId, @MeterId, @Period, @PreviousReading, @CurrentReading, CAST(@ReadAt AS timestamptz), @ReadBy, @Note)
            """,
            new
            {
                snapshot.TapId, snapshot.MeterId, snapshot.Period, snapshot.PreviousReading, snapshot.CurrentReading,
                ReadAt = snapshot.ReadAt.ToUniversalTime().ToString("O"), snapshot.ReadBy, snapshot.Note
            }, tx);      // the bill is created again by the database trigger
    }

    private class SnapshotWrapper
    {
        public ReadingSnapshot? Snapshot { get; set; }
    }
}
