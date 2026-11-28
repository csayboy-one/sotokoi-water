using ClosedXML.Excel;
using Dapper;
using Google.Cloud.Storage.V1;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using Npgsql;
using QuestPDF.Fluent;
using Sotokoi.Api.Infrastructure;
using Sotokoi.Api.Models;
using Sotokoi.Api.Pdf;

namespace Sotokoi.Api.Services;

/// <summary>Builds bill, receipt and monthly payments PDFs, and emails bills and receipts.</summary>
public class DocumentService(NpgsqlDataSource db, IConfiguration config, CurrentUser me, TapService taps,
    ReportService reports, EmailService email, SettingsService settings)
{
    private static async Task<CustomerBlock> CustomerAsync(NpgsqlConnection conn, string tapId) =>
        await conn.QuerySingleAsync<CustomerBlock>(
            """
            SELECT tap_number AS tap_id, household_name, compound_no, compound_name, kabilo
            FROM v_tap_register WHERE tap_number = @tapId
            """, new { tapId });

    public async Task<(byte[] Pdf, string FileName, string TapId, string Period)> BillPdfAsync(int billId)
    {
        await using var conn = await db.OpenConnectionAsync();
        var bill = await conn.QuerySingleOrDefaultAsync<BillRow>(TapService.BillSelect + " WHERE b.bill_id = @billId",
            new { billId }) ?? throw AppException.NotFound("Bill not found.");
        var tap = await taps.GetCheckedAsync(conn, bill.TapId);
        var customer = await CustomerAsync(conn, bill.TapId);
        var earlier = tap.TotalBalance - bill.Balance;     // everything owed apart from this bill
        var committee = await settings.GetLetterheadAsync();
        var pdf = new BillDocument(committee, customer, bill, earlier, tap.TotalBalance).GeneratePdf();
        return (pdf, $"Bill-{bill.TapId}-{bill.Period}.pdf", bill.TapId, bill.Period);
    }

    public async Task<(byte[] Pdf, string FileName, string TapId)> ReceiptPdfAsync(int paymentId)
    {
        await using var conn = await db.OpenConnectionAsync();
        var payment = await conn.QuerySingleOrDefaultAsync<PaymentRow>(
            TapService.PaymentSelect + " WHERE p.payment_id = @paymentId", new { paymentId })
            ?? throw AppException.NotFound("Payment not found.");
        var tap = await taps.GetCheckedAsync(conn, payment.TapId);
        var customer = await CustomerAsync(conn, payment.TapId);

        var paidFor = (await conn.QueryAsync<string>(
            """
            SELECT b.period FROM payment_allocations pa JOIN bills b ON b.bill_id = pa.bill_id
            WHERE pa.payment_id = @paymentId ORDER BY b.period
            """, new { paymentId })).Select(PeriodText.Long).ToList();
        var opening = await conn.ExecuteScalarAsync<decimal>(
            "SELECT applied_to_opening FROM payments WHERE payment_id = @paymentId", new { paymentId });
        if (opening > 0) paidFor.Insert(0, "Earlier balance (paper book)");
        if (payment.PaymentType == "reconnection_fee") paidFor = ["Reconnection fee"];

        var committee = await settings.GetLetterheadAsync();
        var pdf = new ReceiptDocument(committee, customer, payment, paidFor, tap.TotalBalance).GeneratePdf();
        return (pdf, $"Receipt-{payment.ReceiptNo:00000}-{payment.TapId}.pdf", payment.TapId);
    }

    public async Task<(byte[] Pdf, string FileName)> PaymentsReportPdfAsync(string period)
    {
        var lines = await reports.PaymentsForMonthAsync(period);
        var committee = await settings.GetLetterheadAsync();
        var pdf = new PaymentsReportDocument(committee, period, lines).GeneratePdf();
        return (pdf, $"Sotokoi-payments-{period}.pdf");
    }

    public async Task<string> EmailBillAsync(int billId)
    {
        var (pdf, fileName, tapId, period) = await BillPdfAsync(billId);
        var committee = await settings.GetLetterheadAsync();
        return await SendToHouseholdAsync(tapId, $"Sotokoi water bill {PeriodText.Long(period)} – {tapId}",
            $"Dear customer,\n\nPlease find attached your water bill for {PeriodText.Long(period)}.\n\n" +
            $"{committee.Name}\n{committee.Village}", fileName, pdf, "bill", billId, null, committee.Name);
    }

    public async Task<string> EmailReceiptAsync(int paymentId)
    {
        var (pdf, fileName, tapId) = await ReceiptPdfAsync(paymentId);
        var committee = await settings.GetLetterheadAsync();
        return await SendToHouseholdAsync(tapId, $"Sotokoi water payment receipt – {tapId}",
            $"Dear customer,\n\nThank you for your payment. Your receipt is attached.\n\n{committee.Name}\n{committee.Village}",
            fileName, pdf, "receipt", null, paymentId, committee.Name);
    }

    private async Task<string> SendToHouseholdAsync(string tapId, string subject, string body, string fileName,
        byte[] pdf, string type, int? billId, int? paymentId, string committeeName)
    {
        await using var conn = await db.OpenConnectionAsync();
        var address = await conn.ExecuteScalarAsync<string?>(
            "SELECT h.email FROM taps t JOIN households h ON h.household_id = t.household_id WHERE t.tap_id = @tapId",
            new { tapId });
        if (string.IsNullOrWhiteSpace(address))
            throw AppException.BadRequest("This household has no email address. Share by WhatsApp instead.");

        await email.SendAsync(address, subject, body, fileName, pdf, committeeName);
        await conn.ExecuteAsync(
            """
            INSERT INTO messages (tap_id, channel, message_type, bill_id, payment_id, sent_by)
            VALUES (@tapId, 'email', @type, @billId, @paymentId, @Id)
            """, new { tapId, type, billId, paymentId, me.Id });
        return address;
    }

    /// <summary>Records that a member shared a document on WhatsApp from their phone.</summary>
    public async Task LogWhatsAppShareAsync(string tapId, string type, int? billId, int? paymentId)
    {
        await using var conn = await db.OpenConnectionAsync();
        await conn.ExecuteAsync(
            """
            INSERT INTO messages (tap_id, channel, message_type, bill_id, payment_id, sent_by)
            VALUES (@tapId, 'whatsapp', @type, @billId, @paymentId, @Id)
            """, new { tapId, type, billId, paymentId, me.Id });
    }
}

/// <summary>Encrypts the Gmail app password before it is stored, using a key made from the API's secret login key.</summary>
internal static class SecretBox
{
    private static byte[] Key(IConfiguration c) =>
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(c["Jwt:Key"] ?? "sotokoi"));

    public static string Encrypt(IConfiguration c, string plain)
    {
        var nonce = System.Security.Cryptography.RandomNumberGenerator.GetBytes(12);
        var data = System.Text.Encoding.UTF8.GetBytes(plain);
        var cipher = new byte[data.Length];
        var tag = new byte[16];
        using var aes = new System.Security.Cryptography.AesGcm(Key(c), 16);
        aes.Encrypt(nonce, data, cipher, tag);
        return Convert.ToBase64String(nonce.Concat(tag).Concat(cipher).ToArray());
    }

    public static string Decrypt(IConfiguration c, string stored)
    {
        var all = Convert.FromBase64String(stored);
        var nonce = all[..12]; var tag = all[12..28]; var cipher = all[28..];
        var data = new byte[cipher.Length];
        using var aes = new System.Security.Cryptography.AesGcm(Key(c), 16);
        aes.Decrypt(nonce, cipher, tag, data);
        return System.Text.Encoding.UTF8.GetString(data);
    }
}

/// <summary>Sends email through the committee's Gmail account (SMTP, app password).
/// The address and app password are saved by the administrator inside the app; appsettings/user-secrets still work as a fallback.</summary>
public class EmailService(IConfiguration config, NpgsqlDataSource db)
{
    private async Task<(string? From, string? Password)> CredentialsAsync()
    {
        try
        {
            await using var conn = await db.OpenConnectionAsync();
            var row = await conn.QuerySingleOrDefaultAsync<(string From, string Enc)>(
                "SELECT from_address, password_enc FROM email_settings WHERE email_id = 1");
            if (!string.IsNullOrEmpty(row.From) && !string.IsNullOrEmpty(row.Enc))
                return (row.From, SecretBox.Decrypt(config, row.Enc));
        }
        catch { /* table missing or key changed: fall back to the configuration file */ }
        return (config["Smtp:From"], config["Smtp:Password"]);
    }

    /// <summary>The address of the web app, saved when the administrator set up email. Used in reset links.</summary>
    public async Task<string?> AppUrlAsync()
    {
        try
        {
            await using var conn = await db.OpenConnectionAsync();
            var url = await conn.ExecuteScalarAsync<string?>("SELECT app_url FROM email_settings WHERE email_id = 1");
            return string.IsNullOrWhiteSpace(url) ? null : url.Trim().TrimEnd('/');
        }
        catch { return null; }
    }

    public async Task<object> StatusAsync()
    {
        var (from, password) = await CredentialsAsync();
        var ready = !string.IsNullOrWhiteSpace(from) && !from.StartsWith('<') && !string.IsNullOrWhiteSpace(password);
        return new { configured = ready, fromAddress = ready ? from : null, appUrl = await AppUrlAsync() };
    }

    /// <summary>Sends a test email with the details given and, only if Gmail accepts them, saves them.</summary>
    public async Task SetUpAsync(EmailSetupRequest req, int userId)
    {
        var from = (req.FromAddress ?? "").Trim();
        var pass = System.Text.RegularExpressions.Regex.Replace(req.AppPassword ?? "", @"\s", "");
        if (!from.Contains('@')) throw AppException.BadRequest("Enter the Gmail address.");
        if (pass.Length < 8) throw AppException.BadRequest("Enter the Gmail app password (16 letters).");
        var url = (req.AppUrl ?? "").Trim().TrimEnd('/');
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "";

        try
        {
            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(config["Committee:Name"] ?? "Water Committee", from));
            message.To.Add(MailboxAddress.Parse(from));
            message.Subject = "Sotokoi Water Collection App - email test";
            message.Body = new TextPart("plain") { Text = "If you can read this, email is working. Password reset links and receipts will now be emailed." };
            using var smtp = new SmtpClient();
            await smtp.ConnectAsync(config["Smtp:Host"] ?? "smtp.gmail.com", config.GetValue("Smtp:Port", 587), SecureSocketOptions.StartTls);
            await smtp.AuthenticateAsync(from, pass);
            await smtp.SendAsync(message);
            await smtp.DisconnectAsync(true);
        }
        catch (Exception ex)
        {
            throw AppException.BadRequest("Gmail did not accept these details, so nothing was saved. Check the address, that 2-Step Verification is on, and that you typed the 16-letter APP password (not your normal Gmail password). " + ex.Message);
        }

        await using var conn = await db.OpenConnectionAsync();
        await conn.ExecuteAsync(
            """
            INSERT INTO email_settings (email_id, from_address, password_enc, app_url, updated_by)
            VALUES (1, @from, @enc, @url, @userId)
            ON CONFLICT (email_id) DO UPDATE SET from_address = EXCLUDED.from_address, password_enc = EXCLUDED.password_enc,
                app_url = EXCLUDED.app_url, updated_at = now(), updated_by = EXCLUDED.updated_by
            """, new { from, enc = SecretBox.Encrypt(config, pass), url, userId });
    }

    /// <summary>A plain text email (no attachment), used for password reset links.</summary>
    public async Task SendTextAsync(string to, string subject, string body, string? fromName = null)
    {
        var (from, password) = await CredentialsAsync();
        if (string.IsNullOrWhiteSpace(from) || from.StartsWith('<') || string.IsNullOrWhiteSpace(password))
            throw new AppException(503, "Email is not set up yet. Ask the administrator.");

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(fromName ?? config["Committee:Name"] ?? "Water Committee", from));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.Body = new TextPart("plain") { Text = body };

        using var smtp = new SmtpClient();
        await smtp.ConnectAsync(config["Smtp:Host"] ?? "smtp.gmail.com", config.GetValue("Smtp:Port", 587),
            SecureSocketOptions.StartTls);
        await smtp.AuthenticateAsync(from, password);
        await smtp.SendAsync(message);
        await smtp.DisconnectAsync(true);
    }

    public async Task SendAsync(string to, string subject, string body, string fileName, byte[] attachment,
        string? fromName = null)
    {
        var (from, password) = await CredentialsAsync();
        if (string.IsNullOrWhiteSpace(from) || from.StartsWith('<') || string.IsNullOrWhiteSpace(password))
            throw new AppException(503, "Email is not set up yet. Ask the administrator.");

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(fromName ?? config["Committee:Name"] ?? "Water Committee", from));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        var builder = new BodyBuilder { TextBody = body };
        builder.Attachments.Add(fileName, attachment, new ContentType("application", "pdf"));
        message.Body = builder.ToMessageBody();

        using var smtp = new SmtpClient();
        await smtp.ConnectAsync(config["Smtp:Host"] ?? "smtp.gmail.com", config.GetValue("Smtp:Port", 587),
            SecureSocketOptions.StartTls);
        await smtp.AuthenticateAsync(from, password);
        await smtp.SendAsync(message);
        await smtp.DisconnectAsync(true);
    }
}

/// <summary>Copies of the data for the administrator's own computer.</summary>
public class BackupService(NpgsqlDataSource db, IConfiguration config, CurrentUser me, AuditService audit)
{
    // Tables included in the Excel export, in a sensible reading order. Password hashes are left out.
    private static readonly (string Sheet, string Sql)[] Sheets =
    [
        ("Kabilos", "SELECT kabilo_id, code, name FROM kabilos ORDER BY kabilo_id"),
        ("Compounds", "SELECT * FROM compounds ORDER BY compound_no"),
        ("Households", "SELECT * FROM households ORDER BY household_no"),
        ("Taps", "SELECT * FROM taps ORDER BY tap_id"),
        ("Tap register", "SELECT * FROM v_tap_register ORDER BY kabilo, compound_no, tap_number"),
        ("Meters", "SELECT * FROM meters ORDER BY tap_id, installed_on"),
        ("Readings", "SELECT * FROM meter_readings ORDER BY period, tap_id"),
        ("Bills", "SELECT * FROM v_bill_balance ORDER BY period, tap_id"),
        ("Payments", "SELECT * FROM payments ORDER BY receipt_no"),
        ("Allocations", "SELECT * FROM payment_allocations ORDER BY payment_id"),
        ("Disconnections", "SELECT * FROM disconnections ORDER BY disconnected_on"),
        ("Reconnections", "SELECT * FROM reconnections ORDER BY reconnected_on"),
        ("Deleted records", "SELECT deleted_id, record_type, record_ref, label, reason, deleted_by, deleted_at, restorable, restored_at, restored_by FROM deleted_records ORDER BY deleted_at DESC"),
        ("Settings", "SELECT key, value, changed_at FROM settings ORDER BY key"),
        ("Users", "SELECT user_id, full_name, phone, role, active, can_disconnect FROM users ORDER BY user_id")
    ];

    public async Task<byte[]> ExportExcelAsync()
    {
        await using var conn = await db.OpenConnectionAsync();
        using var workbook = new XLWorkbook();
        foreach (var (sheetName, sql) in Sheets)
        {
            var sheet = workbook.Worksheets.Add(sheetName);
            var rows = (await conn.QueryAsync(sql)).Cast<IDictionary<string, object?>>().ToList();
            if (rows.Count == 0) { sheet.Cell(1, 1).Value = "(no records)"; continue; }

            var columns = rows[0].Keys.ToList();
            for (var c = 0; c < columns.Count; c++)
            {
                sheet.Cell(1, c + 1).Value = columns[c];
                sheet.Cell(1, c + 1).Style.Font.Bold = true;
            }
            for (var r = 0; r < rows.Count; r++)
                for (var c = 0; c < columns.Count; c++)
                    sheet.Cell(r + 2, c + 1).Value = ToCell(rows[r][columns[c]]);
            sheet.SheetView.FreezeRows(1);
            sheet.Columns().AdjustToContents(1, Math.Min(rows.Count + 1, 200));
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        await audit.WriteAsync(conn, null, me.Id, "export", "backup", "excel", null, new { at = DateTime.UtcNow });
        return stream.ToArray();
    }

    private static XLCellValue ToCell(object? value) => value switch
    {
        null => Blank.Value,
        DateTime d => d,
        DateOnly d => d.ToDateTime(TimeOnly.MinValue),
        bool b => b,
        int or long or short or decimal or double or float => Convert.ToDouble(value),
        Array a => string.Join(", ", a.Cast<object>()),
        _ => value.ToString() ?? ""
    };

    /// <summary>Streams the newest nightly database dump from the backup bucket.</summary>
    public async Task<(Stream Content, string FileName)> LatestDumpAsync()
    {
        var bucket = config["Backup:Bucket"];
        if (string.IsNullOrWhiteSpace(bucket) || bucket.StartsWith('<'))
            throw new AppException(503, "The backup bucket is not set up yet.");

        var storage = await StorageClient.CreateAsync();     // uses the Cloud Run service account
        var latest = storage.ListObjects(bucket)
            .Where(o => o.Name.EndsWith(".dump"))
            .OrderByDescending(o => o.UpdatedDateTimeOffset)
            .FirstOrDefault() ?? throw AppException.NotFound("No backup has been made yet.");

        var buffer = new MemoryStream();
        await storage.DownloadObjectAsync(latest, buffer);
        buffer.Position = 0;

        await using var conn = await db.OpenConnectionAsync();
        await audit.WriteAsync(conn, null, me.Id, "export", "backup", latest.Name, null, new { at = DateTime.UtcNow });
        return (buffer, latest.Name);
    }
}
