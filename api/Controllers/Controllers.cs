using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sotokoi.Api.Infrastructure;
using Sotokoi.Api.Models;
using Sotokoi.Api.Pdf;
using Sotokoi.Api.Services;

namespace Sotokoi.Api.Controllers;

// Controllers are deliberately thin: they read the request, call one service method and
// return the result. Every rule lives in the Services folder.

[ApiController, Route("api/auth")]
public class AuthController(AuthService auth) : ControllerBase
{
    [HttpPost("login"), AllowAnonymous]
    public Task<LoginResponse> Login(LoginRequest req) => auth.LoginAsync(req);

    /// <summary>Always answers the same way, whether or not the number belongs to a member.</summary>
    [HttpPost("forgot-password"), AllowAnonymous]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest req)
    {
        await auth.ForgotPasswordAsync(req);
        return NoContent();
    }

    [HttpPost("reset-password"), AllowAnonymous]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest req)
    {
        await auth.ResetPasswordWithTokenAsync(req);
        return NoContent();
    }

    [HttpGet("me"), Authorize]
    public Task<object> Me() => auth.MeAsync();

    [HttpPost("change-password"), Authorize]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest req)
    {
        await auth.ChangePasswordAsync(req);
        return NoContent();
    }
}

[ApiController, Route("api/setup")]
public class SetupController(AuthService auth) : ControllerBase
{
    /// <summary>Works once only: creates the first administrator while the users table is empty.</summary>
    [HttpPost("first-admin"), AllowAnonymous]
    public Task<LoginResponse> FirstAdmin(FirstAdminRequest req) => auth.CreateFirstAdminAsync(req);
}

[ApiController, Route("api/users"), Authorize(Roles = "admin")]
public class UsersController(AuthService auth) : ControllerBase
{
    [HttpGet] public Task<IEnumerable<UserRow>> List() => auth.ListUsersAsync();

    [HttpPost]
    public async Task<object> Create(SaveUserRequest req)
    {
        var (userId, memberCode) = await auth.SaveUserAsync(null, req);
        return new { userId, memberCode };
    }

    [HttpPut("{id:int}")]
    public async Task<object> Update(int id, SaveUserRequest req)
    {
        var (userId, memberCode) = await auth.SaveUserAsync(id, req);
        return new { userId, memberCode };
    }

    [HttpGet("{id:int}/phone-history")]
    public Task<IEnumerable<PhoneChangeRow>> PhoneHistory(int id) => auth.PhoneHistoryAsync(id);

    [HttpPost("{id:int}/suspend")]
    public async Task<IActionResult> Suspend(int id, SuspendRequest req) { await auth.SuspendUserAsync(id, req.Reason); return NoContent(); }

    [HttpPost("{id:int}/reactivate")]
    public async Task<IActionResult> Reactivate(int id) { await auth.ReactivateUserAsync(id); return NoContent(); }

    /// <summary>Members who asked for a password reset and are waiting for the administrator.</summary>
    [HttpGet("reset-requests")]
    public Task<IEnumerable<ResetRequestRow>> ResetRequests() => auth.ListResetRequestsAsync();

    /// <summary>Makes a new temporary password and returns it once.</summary>
    [HttpPost("{id:int}/reset-password")]
    public async Task<object> ResetPassword(int id) => new { temporaryPassword = await auth.AdminResetPasswordAsync(id) };
}

[ApiController, Route("api/settings"), Authorize]
public class SettingsController(SettingsService settings, EmailService email, CurrentUser me) : ControllerBase
{
    /// <summary>Is the committee Gmail connected? (the password is never returned)</summary>
    [HttpGet("email"), Authorize(Roles = "admin")]
    public Task<object> EmailStatus() => email.StatusAsync();

    /// <summary>Sends a test email and, if Gmail accepts it, saves the Gmail address and app password.</summary>
    [HttpPut("email"), Authorize(Roles = "admin")]
    public async Task<IActionResult> SetUpEmail(EmailSetupRequest req)
    {
        await email.SetUpAsync(req, me.Id);
        return NoContent();
    }

    [HttpGet] public Task<Dictionary<string, string>> Get() => settings.GetAllAsync();

    /// <summary>The letterhead at the top of bills, receipts and reports.</summary>
    [HttpGet("letterhead")] public Task<CommitteeInfo> Letterhead() => settings.GetLetterheadAsync();

    [HttpPut("letterhead"), Authorize(Roles = "admin")]
    public async Task<IActionResult> UpdateLetterhead(LetterheadRequest req)
    {
        await settings.UpdateLetterheadAsync(req);
        return NoContent();
    }

    [HttpPut, Authorize(Roles = "admin")]
    public async Task<IActionResult> Update(SettingUpdate update)
    {
        await settings.UpdateAsync(update);
        return NoContent();
    }
}

[ApiController, Route("api"), Authorize]
public class RegisterController(RegisterService register, ImportService import) : ControllerBase
{
    [HttpGet("kabilos")] public Task<IEnumerable<KabiloRow>> Kabilos() => register.KabilosAsync();

    [HttpGet("compounds"), Authorize(Roles = "admin")]
    public Task<IEnumerable<CompoundRow>> Compounds([FromQuery] int? kabiloId) => register.CompoundsAsync(kabiloId);

    [HttpGet("households"), Authorize(Roles = "admin")]
    public Task<IEnumerable<HouseholdRow>> Households([FromQuery] int compoundId) => register.HouseholdsAsync(compoundId);

    [HttpPost("register"), Authorize(Roles = "admin")]
    public async Task<object> Register(RegisterTapRequest req) => new { tapId = await register.RegisterTapAsync(req) };

    [HttpPut("compounds/{id:int}"), Authorize(Roles = "admin")]
    public async Task<IActionResult> UpdateCompound(int id, UpdateCompoundRequest req)
    {
        await register.UpdateCompoundAsync(id, req);
        return NoContent();
    }

    [HttpPut("taps/{tapId}"), Authorize(Roles = "admin")]
    public async Task<IActionResult> UpdateTap(string tapId, UpdateTapRequest req)
    {
        await register.UpdateTapAsync(tapId, req);
        return NoContent();
    }

    [HttpPut("households/{id:int}"), Authorize(Roles = "admin")]
    public async Task<IActionResult> UpdateHousehold(int id, UpdateHouseholdRequest req)
    {
        await register.UpdateHouseholdAsync(id, req);
        return NoContent();
    }

    [HttpPost("taps/{tapId}/transfer"), Authorize(Roles = "admin")]
    public async Task<IActionResult> Transfer(string tapId, TransferTapRequest req)
    {
        await register.TransferTapAsync(tapId, req);
        return NoContent();
    }

    [HttpPost("taps/{tapId}/replace-meter"), Authorize(Roles = "admin")]
    public async Task<IActionResult> ReplaceMeter(string tapId, ReplaceMeterRequest req)
    {
        await register.ReplaceMeterAsync(tapId, req);
        return NoContent();
    }

    /// <summary>Bulk import. Send commit=false first to see the check report.</summary>
    [HttpPost("register/import"), Authorize(Roles = "admin")]
    public Task<ImportReport> Import(ImportRequest req) => import.ImportAsync(req);
}

[ApiController, Route("api/taps"), Authorize]
public class TapsController(TapService taps) : ControllerBase
{
    [HttpGet]
    public Task<IEnumerable<TapRegisterRow>> Search([FromQuery] string? search, [FromQuery] string? kabilo,
        [FromQuery] string? status) => taps.SearchAsync(search, kabilo, status);

    [HttpGet("{tapId}")] public Task<TapProfile> Profile(string tapId) => taps.ProfileAsync(tapId);
}

[ApiController, Route("api/periods"), Authorize]
public class PeriodsController(PeriodService periods) : ControllerBase
{
    [HttpGet] public Task<IEnumerable<PeriodRow>> List() => periods.ListAsync();

    [HttpPost, Authorize(Roles = "admin")]
    public Task<PeriodRow> Open(OpenPeriodRequest req) => periods.OpenAsync(req);

    [HttpPost("{period}/reopen"), Authorize(Roles = "admin")]
    public async Task<IActionResult> Reopen(string period)
    {
        await periods.ReopenAsync(period);
        return NoContent();
    }

    [HttpPost("{period}/close"), Authorize(Roles = "admin")]
    public async Task<IActionResult> Close(string period, [FromQuery] bool force = false)
    {
        await periods.CloseAsync(period, force);
        return NoContent();
    }
}

[ApiController, Route("api/readings"), Authorize(Roles = "admin,member")]
public class ReadingsController(ReadingService readings) : ControllerBase
{
    [HttpGet("next/{tapId}")] public Task<NextReadingInfo> Next(string tapId) => readings.NextAsync(tapId);

    [HttpGet("round")]
    public Task<IEnumerable<ReadingListRow>> Round([FromQuery] string? kabilo) => readings.ListAsync(kabilo);

    [HttpPost] public Task<BillRow> Create(NewReadingRequest req) => readings.CreateAsync(req);

    [HttpPost("skip")]
    public async Task<IActionResult> Skip(SkipReadingRequest req)
    {
        await readings.SkipAsync(req);
        return NoContent();
    }

    [HttpPut("{readingId:int}"), Authorize(Roles = "admin")]
    public Task<BillRow> Correct(int readingId, CorrectReadingRequest req) => readings.CorrectAsync(readingId, req);

    [HttpPut("by-bill/{billId:int}"), Authorize(Roles = "admin")]
    public Task<BillRow> CorrectByBill(int billId, CorrectReadingRequest req) => readings.CorrectByBillAsync(billId, req);
}

[ApiController, Route("api/payments"), Authorize(Roles = "admin,member")]
public class PaymentsController(PaymentService payments) : ControllerBase
{
    [HttpPost] public Task<PaymentResult> Create(NewPaymentRequest req) => payments.RecordWaterPaymentAsync(req);

    [HttpPost("reconnection-fee")]
    public Task<PaymentResult> ReconnectionFee(ReconnectionFeeRequest req) => payments.RecordReconnectionFeeAsync(req);

    [HttpPost("{paymentId:int}/reverse"), Authorize(Roles = "admin")]
    public async Task<object> Reverse(int paymentId, ReversePaymentRequest req) =>
        new { reversalId = await payments.ReverseAsync(paymentId, req) };
}

[ApiController, Route("api/disconnections"), Authorize]
public class DisconnectionsController(DisconnectionService service) : ControllerBase
{
    [HttpGet("due")]
    public Task<IEnumerable<DueForDisconnectionRow>> Due([FromQuery] string? kabilo) => service.DueAsync(kabilo);

    [HttpPost, Authorize(Roles = "admin,member")]
    public async Task<IActionResult> Disconnect(DisconnectRequest req)
    {
        await service.DisconnectAsync(req);
        return NoContent();
    }

    [HttpPost("reconnect"), Authorize(Roles = "admin,member")]
    public async Task<IActionResult> Reconnect(ReconnectRequest req)
    {
        await service.ReconnectAsync(req);
        return NoContent();
    }
}

[ApiController, Route("api"), Authorize]
public class DocumentsController(DocumentService documents) : ControllerBase
{
    [HttpGet("bills/{billId:int}/pdf")]
    public async Task<IActionResult> BillPdf(int billId)
    {
        var (pdf, fileName, _, _) = await documents.BillPdfAsync(billId);
        return File(pdf, "application/pdf", fileName);
    }

    [HttpGet("payments/{paymentId:int}/receipt")]
    public async Task<IActionResult> ReceiptPdf(int paymentId)
    {
        var (pdf, fileName, _) = await documents.ReceiptPdfAsync(paymentId);
        return File(pdf, "application/pdf", fileName);
    }

    [HttpPost("bills/{billId:int}/email"), Authorize(Roles = "admin,member")]
    public async Task<object> EmailBill(int billId) => new { sentTo = await documents.EmailBillAsync(billId) };

    [HttpPost("payments/{paymentId:int}/email"), Authorize(Roles = "admin,member")]
    public async Task<object> EmailReceipt(int paymentId) => new { sentTo = await documents.EmailReceiptAsync(paymentId) };

    public record ShareLog(string TapId, string Type, int? BillId, int? PaymentId);

    [HttpPost("messages/whatsapp"), Authorize(Roles = "admin,member")]
    public async Task<IActionResult> LogWhatsApp(ShareLog log)
    {
        await documents.LogWhatsAppShareAsync(log.TapId, log.Type, log.BillId, log.PaymentId);
        return NoContent();
    }
}

[ApiController, Route("api/reports"), Authorize]
public class ReportsController(ReportService reports, DocumentService documents, CurrentUser me) : ControllerBase
{
    /// <summary>Home screen figures. Members get the work counts (meters, disconnections) but no community money figures.</summary>
    [HttpGet("dashboard")]
    public async Task<DashboardData> Dashboard([FromQuery] string? period, [FromQuery] string? kabilo)
    {
        var d = await reports.DashboardForMeAsync(period ?? PeriodText.Current(), string.IsNullOrWhiteSpace(kabilo) ? null : kabilo);
        if (!me.IsAdmin) { d.Billed = 0; d.Collected = 0; d.Outstanding = 0; d.ReconnectionFeesCollected = 0; }
        return d;
    }

    /// <summary>A member's own collections for a month. Everyone sees only their own.</summary>
    [HttpGet("my-collections")]
    public Task<MyCollections> MyCollections([FromQuery] string? period) =>
        reports.MyCollectionsAsync(me.Id, period ?? PeriodText.Current());

    [HttpGet("my-collections.csv")]
    public async Task<IActionResult> MyCollectionsCsv([FromQuery] string? period)
    {
        var (bytes, fileName) = await reports.MyCollectionsCsvAsync(period ?? PeriodText.Current());
        return File(bytes, "text/csv", fileName);
    }

    // These three are for the administrator, and for anyone the administrator switched reports on for (checked in the service)
    [HttpGet("kabilos")]
    public Task<List<DashboardData>> ByKabilo([FromQuery] string period) => reports.KabiloComparisonAsync(period);

    [HttpGet("outstanding")]
    public Task<IEnumerable<TapRegisterRow>> Outstanding([FromQuery] string? kabilo) => reports.OutstandingAsync(kabilo);

    [HttpGet("payments")]
    public Task<List<PaymentReportLine>> Payments([FromQuery] string period) => reports.PaymentsForMonthAsync(period);

    /// <summary>The monthly payments PDF for the whole community.</summary>
    [HttpGet("payments.pdf"), Authorize(Roles = "admin")]
    public async Task<IActionResult> PaymentsPdf([FromQuery] string period)
    {
        var (pdf, fileName) = await documents.PaymentsReportPdfAsync(period);
        return File(pdf, "application/pdf", fileName);
    }
}

/// <summary>Deleting with a reason, the Deleted records list, and restoring.</summary>
[ApiController, Route("api/deletions"), Authorize(Roles = "admin")]
public class DeletionsController(DeletionService deletions) : ControllerBase
{
    [HttpGet("preview")]
    public Task<DeletePreview> Preview([FromQuery] string type, [FromQuery] string reference) =>
        deletions.PreviewAsync(type, reference);

    [HttpPost]
    public async Task<object> Delete(DeleteRequest req) => new { deletedId = await deletions.DeleteAsync(req) };

    [HttpGet]
    public Task<IEnumerable<DeletedRecordRow>> List([FromQuery] string? type, [FromQuery] bool includeRestored = false) =>
        deletions.ListAsync(type, includeRestored);

    [HttpPost("{deletedId:int}/restore")]
    public async Task<IActionResult> Restore(int deletedId)
    {
        await deletions.RestoreAsync(deletedId);
        return NoContent();
    }
}

[ApiController, Route("api/backup"), Authorize(Roles = "admin")]
public class BackupController(BackupService backup) : ControllerBase
{
    [HttpGet("export.xlsx")]
    public async Task<IActionResult> Excel() =>
        File(await backup.ExportExcelAsync(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"Sotokoi-data-{DateTime.UtcNow:yyyy-MM-dd}.xlsx");

    [HttpGet("latest")]
    public async Task<IActionResult> Latest()
    {
        var (content, name) = await backup.LatestDumpAsync();
        return File(content, "application/octet-stream", name);
    }
}
