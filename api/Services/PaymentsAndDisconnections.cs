using Dapper;
using Npgsql;
using Sotokoi.Api.Infrastructure;
using Sotokoi.Api.Models;

namespace Sotokoi.Api.Services;

/// <summary>Water payments, reconnection fees and reversals.</summary>
public class PaymentService(NpgsqlDataSource db, CurrentUser me, AuditService audit, TapService taps, AuthService auth)
{
    private static readonly HashSet<string> Methods = ["cash", "mobile_money", "bank", "cheque"];

    /// <summary>
    /// Records a water payment in one transaction: takes the next receipt number, pays off any
    /// paper-book debt first, then clears bills oldest first.
    /// </summary>
    public async Task<PaymentResult> RecordWaterPaymentAsync(NewPaymentRequest req)
    {
        if (!Methods.Contains(req.Method)) throw AppException.BadRequest("Method must be cash, mobile_money, bank or cheque.");
        if (req.Amount <= 0) throw AppException.BadRequest("Enter an amount above zero.");

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await taps.GetCheckedAsync(conn, req.TapId, tx);

        // Lock the tap so two payments for the same tap are handled one after the other.
        var tap = await conn.QuerySingleAsync<(decimal OpeningBalance, decimal OpeningBalancePaid)>(
            "SELECT opening_balance, opening_balance_paid FROM taps WHERE tap_id = @TapId FOR UPDATE", new { req.TapId }, tx);
        var bills = (await conn.QueryAsync<(int BillId, string Period, decimal Balance)>(
            """
            SELECT bill_id, period, balance FROM v_bill_balance
            WHERE tap_id = @TapId AND balance > 0 ORDER BY period
            """, new { req.TapId }, tx)).ToList();

        var openingDue = tap.OpeningBalance - tap.OpeningBalancePaid;
        var owed = openingDue + bills.Sum(b => b.Balance);
        if (owed <= 0) throw AppException.BadRequest("This tap owes nothing.");
        if (req.Amount > owed) throw AppException.BadRequest($"The amount is more than the D{owed:0.##} owed.");

        var receiptNo = await SettingsService.NextReceiptNoAsync(conn, tx);
        var toOpening = Math.Min(req.Amount, openingDue);
        var paymentId = await conn.ExecuteScalarAsync<int>(
            """
            INSERT INTO payments (receipt_no, tap_id, payment_type, amount, paid_on, method, reference,
                                  received_by, applied_to_opening)
            VALUES (@receiptNo, @TapId, 'water_bill', @Amount, COALESCE(@PaidOn::date, CURRENT_DATE), @Method,
                    @Reference, @Id, @toOpening)
            RETURNING payment_id
            """, new { receiptNo, req.TapId, req.Amount, req.PaidOn, req.Method, req.Reference, me.Id, toOpening }, tx);

        var result = new PaymentResult
        {
            PaymentId = paymentId, ReceiptNo = receiptNo, Amount = req.Amount,
            AppliedToOpening = toOpening, BalanceAfter = owed - req.Amount
        };

        // 1. Paper-book debt first
        if (toOpening > 0)
            await conn.ExecuteAsync(
                "UPDATE taps SET opening_balance_paid = opening_balance_paid + @toOpening WHERE tap_id = @TapId",
                new { toOpening, req.TapId }, tx);

        // 2. Then bills, oldest first
        var left = req.Amount - toOpening;
        foreach (var bill in bills)
        {
            if (left <= 0) break;
            var take = Math.Min(left, bill.Balance);
            await conn.ExecuteAsync(
                "INSERT INTO payment_allocations (payment_id, bill_id, amount) VALUES (@paymentId, @BillId, @take)",
                new { paymentId, bill.BillId, take }, tx);
            result.Allocations.Add(new AllocationLine { Period = bill.Period, Amount = take });
            left -= take;
        }

        await audit.WriteAsync(conn, tx, me.Id, "insert", "payments", paymentId.ToString(), null, result);
        await tx.CommitAsync();
        return result;
    }

    /// <summary>The D200 (setting) reconnection fee. Only for a disconnected tap.</summary>
    public async Task<PaymentResult> RecordReconnectionFeeAsync(ReconnectionFeeRequest req)
    {
        if (!Methods.Contains(req.Method)) throw AppException.BadRequest("Method must be cash, mobile_money, bank or cheque.");
        await using var conn = await db.OpenConnectionAsync();
        if (!await auth.CanDisconnectAsync(conn))
            throw AppException.Forbidden("You are not allowed to record reconnection fees.");
        await using var tx = await conn.BeginTransactionAsync();
        await taps.GetCheckedAsync(conn, req.TapId, tx);

        var status = await conn.ExecuteScalarAsync<string>(
            "SELECT status FROM taps WHERE tap_id = @TapId FOR UPDATE", new { req.TapId }, tx);
        if (status != "disconnected")
            throw AppException.BadRequest(status == "reconnection_fee_paid"
                ? "The reconnection fee is already paid for this tap."
                : "Only a disconnected tap pays a reconnection fee.");

        var fee = await SettingsService.GetIntAsync(conn, "reconnection_fee", tx);
        var receiptNo = await SettingsService.NextReceiptNoAsync(conn, tx);
        var paymentId = await conn.ExecuteScalarAsync<int>(
            """
            INSERT INTO payments (receipt_no, tap_id, payment_type, amount, paid_on, method, reference, received_by)
            VALUES (@receiptNo, @TapId, 'reconnection_fee', @fee, COALESCE(@PaidOn::date, CURRENT_DATE), @Method, @Reference, @Id)
            RETURNING payment_id
            """, new { receiptNo, req.TapId, fee, req.PaidOn, req.Method, req.Reference, me.Id }, tx);
        await DisconnectionService.SetStatusAsync(conn, tx, req.TapId, "disconnected", "reconnection_fee_paid", me.Id,
            $"Reconnection fee D{fee}, receipt {receiptNo}");
        await audit.WriteAsync(conn, tx, me.Id, "insert", "payments", paymentId.ToString(), null,
            new { req.TapId, PaymentType = "reconnection_fee", Amount = fee, receiptNo });
        await tx.CommitAsync();

        return new PaymentResult { PaymentId = paymentId, ReceiptNo = receiptNo, Amount = fee };
    }

    /// <summary>
    /// Admin only. Cancels a payment entered by mistake by adding an opposite entry; nothing is deleted.
    /// </summary>
    public async Task<int> ReverseAsync(int paymentId, ReversePaymentRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Reason)) throw AppException.BadRequest("Give a reason for the reversal.");
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var original = await conn.QuerySingleOrDefaultAsync<(string TapId, string PaymentType, decimal Amount, decimal AppliedToOpening, int? ReversesPaymentId, int ReceiptNo)>(
            """
            SELECT tap_id, payment_type, amount, applied_to_opening, reverses_payment_id, receipt_no
            FROM payments WHERE payment_id = @paymentId FOR UPDATE
            """, new { paymentId }, tx);
        if (original.TapId is null) throw AppException.NotFound("Payment not found.");
        if (original.ReversesPaymentId is not null) throw AppException.BadRequest("A reversal can't itself be reversed.");
        var already = await conn.ExecuteScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM payments WHERE reverses_payment_id = @paymentId)", new { paymentId }, tx);
        if (already) throw AppException.Conflict("This payment has already been reversed.");

        var tapStatus = await conn.ExecuteScalarAsync<string>(
            "SELECT status FROM taps WHERE tap_id = @TapId FOR UPDATE", new { original.TapId }, tx);
        if (original.PaymentType == "reconnection_fee" && tapStatus != "reconnection_fee_paid")
            throw AppException.Conflict("The tap has already been reconnected; this fee can no longer be reversed.");

        var receiptNo = await SettingsService.NextReceiptNoAsync(conn, tx);
        var reversalId = await conn.ExecuteScalarAsync<int>(
            """
            INSERT INTO payments (receipt_no, tap_id, payment_type, amount, paid_on, method, received_by,
                                  applied_to_opening, reverses_payment_id, note)
            SELECT @receiptNo, tap_id, payment_type, amount, CURRENT_DATE, method, @Id,
                   applied_to_opening, payment_id, @Reason
            FROM payments WHERE payment_id = @paymentId
            RETURNING payment_id
            """, new { receiptNo, me.Id, req.Reason, paymentId }, tx);

        // Undo exactly what the original did
        await conn.ExecuteAsync(
            """
            INSERT INTO payment_allocations (payment_id, bill_id, amount)
            SELECT @reversalId, bill_id, -amount FROM payment_allocations WHERE payment_id = @paymentId
            """, new { reversalId, paymentId }, tx);
        if (original.AppliedToOpening > 0)
            await conn.ExecuteAsync(
                "UPDATE taps SET opening_balance_paid = opening_balance_paid - @AppliedToOpening WHERE tap_id = @TapId",
                new { original.AppliedToOpening, original.TapId }, tx);
        if (original.PaymentType == "reconnection_fee")
            await DisconnectionService.SetStatusAsync(conn, tx, original.TapId, "reconnection_fee_paid", "disconnected",
                me.Id, $"Fee reversed: {req.Reason}");

        // shown in the Deleted records list too, so every cancelled payment has its reason in one place
        await conn.ExecuteAsync(
            """
            INSERT INTO deleted_records (record_type, record_ref, label, reason, detail, restorable, deleted_by)
            VALUES ('payment', @ref, @label, @Reason, CAST(@detail AS jsonb), FALSE, @Id)
            """,
            new
            {
                @ref = original.ReceiptNo.ToString("00000"),
                label = $"Payment receipt {original.ReceiptNo:00000} · D{original.Amount:0.##} · {original.TapId}",
                req.Reason, me.Id,
                detail = System.Text.Json.JsonSerializer.Serialize(new { original.TapId, original.Amount, reversalId })
            }, tx);
        await audit.WriteAsync(conn, tx, me.Id, "reverse", "payments", paymentId.ToString(),
            new { original.TapId, original.Amount }, new { reversalId, req.Reason });
        await tx.CommitAsync();
        return reversalId;
    }
}

/// <summary>The three-month rule, disconnections and reconnections.</summary>
public class DisconnectionService(NpgsqlDataSource db, CurrentUser me, AuditService audit, TapService taps, AuthService auth)
{
    /// <summary>The "Due for Disconnection" page, with the unpaid months spelled out.</summary>
    public async Task<IEnumerable<DueForDisconnectionRow>> DueAsync(string? kabilo)
    {
        await using var conn = await db.OpenConnectionAsync();
        var scope = await KabiloScope.LoadAsync(conn, me);
        return await conn.QueryAsync<DueForDisconnectionRow>(
            """
            SELECT d.kabilo, d.compound_no, d.compound_name, d.household_name, d.tap_number,
                   d.consecutive_unpaid_months, d.outstanding,
                   (SELECT string_agg(b.period || ' D' || trim(to_char(b.balance, 'FM999999990.##')), ', ' ORDER BY b.period)
                      FROM v_bill_balance b
                     WHERE b.tap_id = d.tap_number AND b.balance > 0 AND b.due_date < CURRENT_DATE) AS unpaid_months
            FROM v_due_for_disconnection d
            WHERE (@kabilo::text IS NULL OR d.kabilo = @kabilo)
              AND (@all OR d.kabilo = ANY(@names))
            """, new { kabilo, all = scope.All, names = scope.All ? new[] { "*" } : scope.Names });
    }

    public async Task DisconnectAsync(DisconnectRequest req)
    {
        await using var conn = await db.OpenConnectionAsync();
        if (!await auth.CanDisconnectAsync(conn))
            throw AppException.Forbidden("You are not allowed to record disconnections.");
        await using var tx = await conn.BeginTransactionAsync();

        var tap = await taps.GetCheckedAsync(conn, req.TapId, tx);
        if (tap.ConnectionStatus != "due_for_disconnection")
            throw AppException.BadRequest("Only taps on the Due for Disconnection list can be disconnected.");

        var id = await conn.ExecuteScalarAsync<int>(
            """
            INSERT INTO disconnections (tap_id, disconnected_on, reason, outstanding, recorded_by)
            VALUES (@TapId, @DisconnectedOn::date, COALESCE(NULLIF(@Reason, ''), '3 consecutive unpaid months'),
                    @outstanding, @Id)
            RETURNING disconnection_id
            """, new { req.TapId, req.DisconnectedOn, req.Reason, outstanding = tap.TotalBalance, me.Id }, tx);
        await SetStatusAsync(conn, tx, req.TapId, "connected", "disconnected", me.Id, "Disconnected for non-payment");
        await audit.WriteAsync(conn, tx, me.Id, "insert", "disconnections", id.ToString(), null,
            new { req.TapId, req.DisconnectedOn, Outstanding = tap.TotalBalance });
        await tx.CommitAsync();
    }

    public async Task ReconnectAsync(ReconnectRequest req)
    {
        await using var conn = await db.OpenConnectionAsync();
        if (!await auth.CanDisconnectAsync(conn))
            throw AppException.Forbidden("You are not allowed to record reconnections.");
        await using var tx = await conn.BeginTransactionAsync();
        await taps.GetCheckedAsync(conn, req.TapId, tx);

        var status = await conn.ExecuteScalarAsync<string>(
            "SELECT status FROM taps WHERE tap_id = @TapId FOR UPDATE", new { req.TapId }, tx);
        if (status != "reconnection_fee_paid")
            throw AppException.BadRequest("Record the reconnection fee before reconnecting.");

        var disconnectionId = await conn.ExecuteScalarAsync<int>(
            """
            SELECT d.disconnection_id FROM disconnections d
            WHERE d.tap_id = @TapId
              AND NOT EXISTS (SELECT 1 FROM reconnections rc WHERE rc.disconnection_id = d.disconnection_id)
            ORDER BY d.disconnected_on DESC, d.disconnection_id DESC LIMIT 1
            """, new { req.TapId }, tx);
        var feePaymentId = await conn.ExecuteScalarAsync<int>(
            """
            SELECT p.payment_id FROM payments p
            WHERE p.tap_id = @TapId AND p.payment_type = 'reconnection_fee' AND p.reverses_payment_id IS NULL
              AND NOT EXISTS (SELECT 1 FROM payments x WHERE x.reverses_payment_id = p.payment_id)
              AND NOT EXISTS (SELECT 1 FROM reconnections rc WHERE rc.fee_payment_id = p.payment_id)
            ORDER BY p.payment_id DESC LIMIT 1
            """, new { req.TapId }, tx);
        if (disconnectionId == 0 || feePaymentId == 0)
            throw AppException.Conflict("No open disconnection with a paid fee was found for this tap.");

        var lastReading = await conn.ExecuteScalarAsync<int>(
            "SELECT previous_reading FROM v_next_previous_reading WHERE tap_id = @TapId", new { req.TapId }, tx);
        if (req.ReadingAtReconnection < lastReading)
            throw AppException.BadRequest($"The meter reading can't be below the last reading ({lastReading}).");

        await conn.ExecuteAsync(
            """
            INSERT INTO reconnections (disconnection_id, fee_payment_id, reconnected_on, reading_at_reconnection, recorded_by)
            VALUES (@disconnectionId, @feePaymentId, @ReconnectedOn::date, @ReadingAtReconnection, @Id)
            """, new { disconnectionId, feePaymentId, req.ReconnectedOn, req.ReadingAtReconnection, me.Id }, tx);
        await SetStatusAsync(conn, tx, req.TapId, "reconnection_fee_paid", "connected", me.Id, "Physically reconnected");
        await audit.WriteAsync(conn, tx, me.Id, "insert", "reconnections", req.TapId, null, req);
        await tx.CommitAsync();
    }

    /// <summary>Changes the stored status of a tap and records the change in status_history.</summary>
    internal static async Task SetStatusAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string tapId,
        string from, string to, int userId, string reason)
    {
        await conn.ExecuteAsync(
            "UPDATE taps SET status = @to, status_since = now() WHERE tap_id = @tapId",
            new { to, tapId }, tx);
        await conn.ExecuteAsync(
            """
            INSERT INTO status_history (tap_id, from_status, to_status, changed_by, reason)
            VALUES (@tapId, @from, @to, @userId, @reason)
            """, new { tapId, from, to, userId, reason }, tx);
    }
}
