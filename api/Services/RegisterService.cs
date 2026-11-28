using Dapper;
using Npgsql;
using Sotokoi.Api.Infrastructure;
using Sotokoi.Api.Models;

namespace Sotokoi.Api.Services;

/// <summary>The village register: Kabilo, compound, household, tap, meter.</summary>
public class RegisterService(NpgsqlDataSource db, CurrentUser me, AuditService audit)
{
    public async Task<IEnumerable<KabiloRow>> KabilosAsync()
    {
        await using var conn = await db.OpenConnectionAsync();
        var scope = await KabiloScope.LoadAsync(conn, me);
        return await conn.QueryAsync<KabiloRow>(
            "SELECT kabilo_id, code, name FROM kabilos WHERE (@all OR name = ANY(@names)) ORDER BY name",
            new { all = scope.All, names = scope.All ? new[] { "*" } : scope.Names });
    }

    public async Task<IEnumerable<CompoundRow>> CompoundsAsync(int? kabiloId)
    {
        await using var conn = await db.OpenConnectionAsync();
        return await conn.QueryAsync<CompoundRow>(
            """
            SELECT c.compound_id, c.compound_no, c.compound_name, c.kabilo_id, k.name AS kabilo
            FROM compounds c JOIN kabilos k ON k.kabilo_id = c.kabilo_id
            WHERE c.deleted_at IS NULL AND (@kabiloId::int IS NULL OR c.kabilo_id = @kabiloId)
            ORDER BY c.compound_no
            """, new { kabiloId });
    }

    public async Task<IEnumerable<HouseholdRow>> HouseholdsAsync(int compoundId)
    {
        await using var conn = await db.OpenConnectionAsync();
        return await conn.QueryAsync<HouseholdRow>(
            """
            SELECT household_id, household_no, compound_id, head_name, phone, whatsapp, email, active
            FROM households WHERE compound_id = @compoundId AND deleted_at IS NULL ORDER BY household_no
            """, new { compoundId });
    }

    /// <summary>
    /// The registration form: creates (or reuses) the compound and household, then the tap and its meter.
    /// The database generates compound no., household no. and tap ID. Returns the new tap ID.
    /// </summary>
    public async Task<string> RegisterTapAsync(RegisterTapRequest req)
    {
        if (req.StartReading < 0) throw AppException.BadRequest("Start reading can't be negative.");
        if (req.OpeningBalance < 0) throw AppException.BadRequest("Amount owed can't be negative.");

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var tapId = await RegisterTapAsync(conn, tx, req);
        await tx.CommitAsync();
        return tapId;
    }

    /// <summary>Shared by the form and the bulk import, inside the caller's transaction.</summary>
    internal async Task<string> RegisterTapAsync(NpgsqlConnection conn, NpgsqlTransaction tx, RegisterTapRequest req)
    {
        // 1. Compound: existing one (must be in the chosen Kabilo) or a new one
        int compoundId;
        if (req.CompoundId is int existingCompound)
        {
            var kabilo = await conn.ExecuteScalarAsync<int?>(
                "SELECT kabilo_id FROM compounds WHERE compound_id = @existingCompound AND deleted_at IS NULL",
                new { existingCompound }, tx) ?? throw AppException.NotFound("Compound not found.");
            if (kabilo != req.KabiloId) throw AppException.BadRequest("That compound belongs to another Kabilo.");
            compoundId = existingCompound;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(req.CompoundName)) throw AppException.BadRequest("Enter the compound name.");
            var compoundNo = req.CompoundNo?.Trim().ToUpperInvariant() ?? "";
            var code = await conn.ExecuteScalarAsync<string>(
                "SELECT code FROM kabilos WHERE kabilo_id = @KabiloId", new { req.KabiloId }, tx)
                ?? throw AppException.NotFound("Kabilo not found.");
            if (compoundNo != "" && compoundNo.All(char.IsDigit))
                compoundNo = $"{code}-{compoundNo.PadLeft(3, '0')}";           // 14 becomes BD-014
            if (compoundNo != "" && !System.Text.RegularExpressions.Regex.IsMatch(compoundNo, $"^{code}-[0-9]{{3}}$"))
                throw AppException.BadRequest($"\"{req.CompoundNo}\" is not a valid compound number. Type it like {code}-014 or just 14, or untick the paper-number box so the system numbers it.");
            compoundId = await conn.ExecuteScalarAsync<int>(
                """
                INSERT INTO compounds (compound_no, compound_name, kabilo_id, created_by)
                VALUES (NULLIF(@CompoundNo, ''), @CompoundName, @KabiloId, @Id)
                RETURNING compound_id
                """, new { CompoundNo = compoundNo, CompoundName = req.CompoundName.Trim(), req.KabiloId, me.Id }, tx);
        }

        // 2. Household: existing one (must be in that compound) or a new one
        int householdId;
        if (req.HouseholdId is int existingHousehold)
        {
            var compound = await conn.ExecuteScalarAsync<int?>(
                "SELECT compound_id FROM households WHERE household_id = @existingHousehold AND deleted_at IS NULL",
                new { existingHousehold }, tx) ?? throw AppException.NotFound("Household not found.");
            if (compound != compoundId) throw AppException.BadRequest("That household belongs to another compound.");
            householdId = existingHousehold;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(req.HeadName)) throw AppException.BadRequest("Enter the household head's name.");
            householdId = await conn.ExecuteScalarAsync<int>(
                """
                INSERT INTO households (compound_id, head_name, phone, whatsapp, email, created_by)
                VALUES (@compoundId, @HeadName, NULLIF(@Phone, ''), NULLIF(@Whatsapp, ''), NULLIF(@Email, ''), @Id)
                RETURNING household_id
                """, new { compoundId, HeadName = req.HeadName.Trim(), req.Phone, req.Whatsapp, req.Email, me.Id }, tx);
        }

        // 3. Tap (ID generated by the database trigger) and its meter
        var tapId = await conn.ExecuteScalarAsync<string>(
            """
            INSERT INTO taps (household_id, connection_date, opening_balance, note, created_by)
            VALUES (@householdId, @ConnectionDate::date, @OpeningBalance, NULLIF(@Note, ''), @Id)
            RETURNING tap_id
            """, new { householdId, req.ConnectionDate, req.OpeningBalance, req.Note, me.Id }, tx);
        await conn.ExecuteAsync(
            """
            INSERT INTO meters (tap_id, serial_no, installed_on, start_reading)
            VALUES (@tapId, NULLIF(@MeterSerial, ''), @ConnectionDate::date, @StartReading)
            """, new { tapId, req.MeterSerial, req.ConnectionDate, req.StartReading }, tx);

        await audit.WriteAsync(conn, tx, me.Id, "insert", "taps", tapId, null, req);
        return tapId;
    }

    public async Task UpdateCompoundAsync(int compoundId, UpdateCompoundRequest req)
    {
        var name = (req.CompoundName ?? "").Trim();
        if (name == "") throw AppException.BadRequest("Enter the compound name.");
        if (name.Length > 100) throw AppException.BadRequest("The compound name can be at most 100 characters.");
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var before = await conn.ExecuteScalarAsync<string?>(
            "SELECT compound_name FROM compounds WHERE compound_id = @compoundId AND deleted_at IS NULL FOR UPDATE",
            new { compoundId }, tx) ?? throw AppException.NotFound("Compound not found.");
        await conn.ExecuteAsync("UPDATE compounds SET compound_name = @name WHERE compound_id = @compoundId",
            new { name, compoundId }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "update", "compounds", compoundId.ToString(),
            new { compoundName = before }, new { compoundName = name });
        await tx.CommitAsync();
    }

    public async Task UpdateTapAsync(string tapId, UpdateTapRequest req)
    {
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var before = await conn.QuerySingleOrDefaultAsync<(string? Note, bool Found)>(
            "SELECT note, TRUE FROM taps WHERE tap_id = @tapId AND deleted_at IS NULL FOR UPDATE", new { tapId }, tx);
        if (!before.Found) throw AppException.NotFound("Tap not found.");
        await conn.ExecuteAsync("UPDATE taps SET note = NULLIF(@Note, '') WHERE tap_id = @tapId",
            new { Note = req.Note?.Trim(), tapId }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "update", "taps", tapId, new { note = before.Note }, new { note = req.Note });
        await tx.CommitAsync();
    }

    public async Task UpdateHouseholdAsync(int householdId, UpdateHouseholdRequest req)
    {
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var before = await conn.QuerySingleOrDefaultAsync<HouseholdRow>(
            """
            SELECT household_id, household_no, compound_id, head_name, phone, whatsapp, email, active
            FROM households WHERE household_id = @householdId AND deleted_at IS NULL FOR UPDATE
            """, new { householdId }, tx) ?? throw AppException.NotFound("Household not found.");

        await conn.ExecuteAsync(
            """
            UPDATE households SET head_name = @HeadName, phone = NULLIF(@Phone, ''),
                   whatsapp = NULLIF(@Whatsapp, ''), email = NULLIF(@Email, ''), active = @Active
            WHERE household_id = @householdId
            """, new { req.HeadName, req.Phone, req.Whatsapp, req.Email, req.Active, householdId }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "update", "households", householdId.ToString(), before, req);
        await tx.CommitAsync();
    }

    /// <summary>Moves a tap to another household. The tap keeps its ID and full history.</summary>
    public async Task TransferTapAsync(string tapId, TransferTapRequest req)
    {
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var from = await conn.ExecuteScalarAsync<int?>(
            "SELECT household_id FROM taps WHERE tap_id = @tapId FOR UPDATE", new { tapId }, tx)
            ?? throw AppException.NotFound("Tap not found.");
        var to = await conn.ExecuteScalarAsync<int?>(
            "SELECT household_id FROM households WHERE household_no = @no AND active AND deleted_at IS NULL",
            new { no = req.ToHouseholdNo.Trim().ToUpperInvariant() }, tx)
            ?? throw AppException.NotFound($"Household {req.ToHouseholdNo} not found.");
        if (from == to) throw AppException.BadRequest("The tap already belongs to that household.");

        await conn.ExecuteAsync("UPDATE taps SET household_id = @to WHERE tap_id = @tapId", new { to, tapId }, tx);
        await conn.ExecuteAsync(
            """
            INSERT INTO tap_transfers (tap_id, from_household_id, to_household_id, transfer_date, reason, recorded_by)
            VALUES (@tapId, @from, @to, @TransferDate::date, @Reason, @Id)
            """, new { tapId, from, to, req.TransferDate, req.Reason, me.Id }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "transfer", "taps", tapId, new { householdId = from }, req);
        await tx.CommitAsync();
    }

    /// <summary>Closes the old meter at its final reading and starts a new one.</summary>
    public async Task ReplaceMeterAsync(string tapId, ReplaceMeterRequest req)
    {
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var current = await conn.QuerySingleOrDefaultAsync<(int MeterId, int PreviousReading)>(
            """
            SELECT m.meter_id, v.previous_reading FROM meters m
            JOIN v_next_previous_reading v ON v.meter_id = m.meter_id
            WHERE m.tap_id = @tapId AND m.removed_on IS NULL
            FOR UPDATE OF m
            """, new { tapId }, tx);
        if (current.MeterId == 0) throw AppException.NotFound("This tap has no active meter.");
        if (req.FinalReading < current.PreviousReading)
            throw AppException.BadRequest($"The old meter's final reading can't be below {current.PreviousReading}.");

        await conn.ExecuteAsync(
            """
            UPDATE meters SET removed_on = @ChangedOn::date, final_reading = @FinalReading, removal_reason = @Reason
            WHERE meter_id = @MeterId
            """, new { req.ChangedOn, req.FinalReading, req.Reason, current.MeterId }, tx);
        await conn.ExecuteAsync(
            """
            INSERT INTO meters (tap_id, serial_no, installed_on, start_reading)
            VALUES (@tapId, NULLIF(@NewSerial, ''), @ChangedOn::date, @StartReading)
            """, new { tapId, req.NewSerial, req.ChangedOn, req.StartReading }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "replace_meter", "meters", tapId,
            new { current.MeterId, current.PreviousReading }, req);
        await tx.CommitAsync();
    }
}

/// <summary>
/// Loads the existing paper register in bulk. With Commit = false it only checks the rows and
/// reports problems (nothing is saved). Rows sharing a Kabilo + compound name share one compound;
/// rows sharing that compound + household head share one household.
/// </summary>
public class ImportService(NpgsqlDataSource db, RegisterService register)
{
    public async Task<ImportReport> ImportAsync(ImportRequest req)
    {
        var report = new ImportReport { Rows = req.Rows.Length };
        await using var conn = await db.OpenConnectionAsync();
        var kabilos = (await conn.QueryAsync<KabiloRow>("SELECT kabilo_id, code, name FROM kabilos"))
            .ToDictionary(k => k.Name.ToLowerInvariant());

        // Check every row first
        for (var i = 0; i < req.Rows.Length; i++)
        {
            var r = req.Rows[i];
            var line = $"Row {i + 2}";      // +2: row 1 of the spreadsheet is the header
            if (!kabilos.ContainsKey((r.Kabilo ?? "").Trim().ToLowerInvariant()))
                report.Problems.Add($"{line}: unknown Kabilo '{r.Kabilo}' (use Baduma, Central or Forest).");
            if (string.IsNullOrWhiteSpace(r.CompoundName)) report.Problems.Add($"{line}: compound name is empty.");
            if (string.IsNullOrWhiteSpace(r.HouseholdHead)) report.Problems.Add($"{line}: household head is empty.");
            if (r.StartReading < 0) report.Problems.Add($"{line}: start reading is negative.");
            if (r.OpeningBalance < 0) report.Problems.Add($"{line}: amount owed is negative.");
            if (r.ConnectionDate > DateTime.Today) report.Problems.Add($"{line}: connection date is in the future.");
        }
        var duplicates = req.Rows
            .Where(r => !string.IsNullOrWhiteSpace(r.MeterSerial))
            .GroupBy(r => r.MeterSerial!.Trim())
            .Where(g => g.Count() > 1)
            .Select(g => g.Key);
        foreach (var serial in duplicates) report.Problems.Add($"Meter serial {serial} appears more than once.");

        if (report.Problems.Count > 0) return report;

        // Then save (or rehearse) inside one transaction
        await using var tx = await conn.BeginTransactionAsync();
        var compoundIds = new Dictionary<string, int>();
        var householdIds = new Dictionary<string, int>();

        foreach (var r in req.Rows)
        {
            var kabilo = kabilos[r.Kabilo.Trim().ToLowerInvariant()];
            var compoundKey = $"{kabilo.KabiloId}|{r.CompoundName.Trim().ToLowerInvariant()}";
            var householdKey = $"{compoundKey}|{r.HouseholdHead.Trim().ToLowerInvariant()}";
            compoundIds.TryGetValue(compoundKey, out var compoundId);
            householdIds.TryGetValue(householdKey, out var householdId);

            var tapId = await register.RegisterTapAsync(conn, tx, new RegisterTapRequest(
                kabilo.KabiloId,
                compoundId == 0 ? null : compoundId, r.CompoundName, r.CompoundNo,
                householdId == 0 ? null : householdId, r.HouseholdHead,
                r.Phone, r.Whatsapp, r.Email, r.MeterSerial, r.StartReading, r.ConnectionDate,
                r.OpeningBalance, "Imported from the paper register"));

            if (compoundId == 0 || householdId == 0)
            {
                var ids = await conn.QuerySingleAsync<(int HouseholdId, int CompoundId)>(
                    "SELECT h.household_id, h.compound_id FROM taps t JOIN households h USING (household_id) WHERE t.tap_id = @tapId",
                    new { tapId }, tx);
                if (compoundId == 0) { compoundIds[compoundKey] = ids.CompoundId; report.NewCompounds++; }
                if (householdId == 0) { householdIds[householdKey] = ids.HouseholdId; report.NewHouseholds++; }
            }
            report.NewTaps++;
        }

        if (req.Commit) { await tx.CommitAsync(); report.Committed = true; }
        else await tx.RollbackAsync();      // rehearsal: nothing is kept
        return report;
    }
}
