namespace Sotokoi.Api.Models;

// =====================================================================
// Requests: what the phone or laptop sends to the API (JSON bodies)
// =====================================================================

public record LoginRequest(string Phone, string MemberId, string Password);
public record ForgotPasswordRequest(string Phone);
public record ResetPasswordRequest(string Token, string NewPassword);
public record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public record FirstAdminRequest(string FullName, string Phone, string Password, string? Email = null);

public record SuspendRequest(string Reason);
public record SaveUserRequest(string FullName, string Phone, string Role, bool Active,
    bool CanDisconnect, int[] KabiloIds, string? NewPassword, string? Email = null,
    bool CanViewReports = false, bool CanDownloadCollections = false, string? PhoneChangeReason = null);

public record EmailSetupRequest(string FromAddress, string AppPassword, string? AppUrl);

public class PhoneChangeRow
{
    public string OldPhone { get; set; } = "";
    public string NewPhone { get; set; } = "";
    public string Reason { get; set; } = "";
    public string ChangedBy { get; set; } = "";
    public DateTime ChangedAt { get; set; }
}

public record RegisterTapRequest(
    int KabiloId,
    int? CompoundId,            // existing compound, or null to create one
    string? CompoundName,       // for a new compound
    string? CompoundNo,         // optional: number from the paper register, e.g. BD-014
    int? HouseholdId,           // existing household, or null to create one
    string? HeadName,           // for a new household
    string? Phone, string? Whatsapp, string? Email,
    string? MeterSerial, int StartReading, DateTime ConnectionDate,
    decimal OpeningBalance, string? Note);

public record UpdateHouseholdRequest(string HeadName, string? Phone, string? Whatsapp, string? Email, bool Active);
public record TransferTapRequest(string ToHouseholdNo, DateTime TransferDate, string? Reason);   // e.g. BD-014-03
public record ReplaceMeterRequest(int FinalReading, string? NewSerial, int StartReading, DateTime ChangedOn, string? Reason);

public record ImportRow(string Kabilo, string? CompoundNo, string CompoundName, string HouseholdHead,
    string? Phone, string? Whatsapp, string? Email, string? MeterSerial, int StartReading,
    DateTime ConnectionDate, decimal OpeningBalance);
public record ImportRequest(bool Commit, ImportRow[] Rows);

public record OpenPeriodRequest(string Period);
public record NewReadingRequest(string TapId, string Period, int CurrentReading, string? Note);
public record CorrectReadingRequest(int CurrentReading, string Reason);
public record SkipReadingRequest(string TapId, string Period, string Reason);

public record NewPaymentRequest(string TapId, decimal Amount, string Method, string? Reference, DateTime? PaidOn);
public record ReversePaymentRequest(string Reason);
public record ReconnectionFeeRequest(string TapId, string Method, string? Reference, DateTime? PaidOn);
public record DisconnectRequest(string TapId, DateTime DisconnectedOn, string? Reason);
public record ReconnectRequest(string TapId, DateTime ReconnectedOn, int ReadingAtReconnection);

public record SettingUpdate(string Key, string Value);
public record UpdateCompoundRequest(string CompoundName);
public record UpdateTapRequest(string? Note);
public record DeleteRequest(string Type, string Reference, string Reason);
public record LetterheadRequest(string Name, string? Village, string? Region, string? Phones, string? Email);

// =====================================================================
// Responses: rows read from the database (Dapper fills these in)
// =====================================================================

/// <summary>What the confirmation box shows before the administrator writes the reason.</summary>
public class DeletePreview
{
    public string Type { get; set; } = "";
    public string Reference { get; set; } = "";
    public string Label { get; set; } = "";
    public int Households { get; set; }
    public int Taps { get; set; }
    public decimal Owed { get; set; }
    public string? Blocked { get; set; }      // set when this record can't be deleted, with the reason
}

public class DeletedRecordRow
{
    public int DeletedId { get; set; }
    public string RecordType { get; set; } = "";
    public string RecordRef { get; set; } = "";
    public string Label { get; set; } = "";
    public string Reason { get; set; } = "";
    public string DeletedBy { get; set; } = "";
    public DateTime DeletedAt { get; set; }
    public bool Restorable { get; set; }
    public DateTime? RestoredAt { get; set; }
    public string? RestoredBy { get; set; }
}

public class LetterheadRow
{
    public string Name { get; set; } = "";
    public string Village { get; set; } = "";
    public string Region { get; set; } = "";
    public string Phones { get; set; } = "";
    public string Email { get; set; } = "";
}

public class UserRow
{
    public int UserId { get; set; }
    public string FullName { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Role { get; set; } = "";
    public bool Active { get; set; }
    public bool CanDisconnect { get; set; }
    public bool CanViewReports { get; set; }
    public bool CanDownloadCollections { get; set; }
    public bool MustChangePassword { get; set; }
    public string? PasswordHash { get; set; }
    public string? Email { get; set; }
    public string MemberCode { get; set; } = "";          // the Member ID, e.g. M-7K3Q9X
    public int FailedLogins { get; set; }
    public DateTime? SuspendedAt { get; set; }
    public string? SuspendedReason { get; set; }
    public bool IsLocked { get; set; }
    public int[] KabiloIds { get; set; } = [];
}

public class ResetRequestRow
{
    public int ResetId { get; set; }
    public int UserId { get; set; }
    public string FullName { get; set; } = "";
    public string Phone { get; set; } = "";
    public string MemberCode { get; set; } = "";
    public DateTime RequestedAt { get; set; }
    public bool Emailed { get; set; }
}

public class LoginResponse
{
    public string Token { get; set; } = "";
    public int UserId { get; set; }
    public string FullName { get; set; } = "";
    public string Role { get; set; } = "";
    public bool CanDisconnect { get; set; }
    public bool CanViewReports { get; set; }
    public bool CanDownloadCollections { get; set; }
    public bool MustChangePassword { get; set; }
    public string MemberCode { get; set; } = "";
}

public class KabiloRow
{
    public int KabiloId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
}

public class CompoundRow
{
    public int CompoundId { get; set; }
    public string CompoundNo { get; set; } = "";
    public string CompoundName { get; set; } = "";
    public int KabiloId { get; set; }
    public string Kabilo { get; set; } = "";
}

public class HouseholdRow
{
    public int HouseholdId { get; set; }
    public string HouseholdNo { get; set; } = "";
    public int CompoundId { get; set; }
    public string HeadName { get; set; } = "";
    public string? Phone { get; set; }
    public string? Whatsapp { get; set; }
    public string? Email { get; set; }
    public bool Active { get; set; }
}

/// <summary>One row of v_tap_register: everything on the committee's registration form.</summary>
public class TapRegisterRow
{
    public string CompoundName { get; set; } = "";
    public string CompoundNo { get; set; } = "";
    public string HouseholdName { get; set; } = "";
    public string HouseholdNo { get; set; } = "";
    public string Kabilo { get; set; } = "";
    public string? Phone { get; set; }
    public string? Whatsapp { get; set; }
    public string TapNumber { get; set; } = "";
    public string ConnectionStatus { get; set; } = "";
    public DateTime ConnectionDate { get; set; }
    public int? PreviousUnit { get; set; }
    public int? CurrentUnit { get; set; }
    public int? UnitConsumed { get; set; }
    public decimal? AmountPayable { get; set; }
    public decimal? AmountPaid { get; set; }
    public decimal TotalBalance { get; set; }
    public string? PaymentStatus { get; set; }
    public DateTime? LastPaymentDate { get; set; }
    public string? LastPaymentMethod { get; set; }
    public int ConsecutiveUnpaidMonths { get; set; }
    public DateTime? LastDisconnectionDate { get; set; }
    public DateTime? LastReconnectionDate { get; set; }
    public string? Note { get; set; }
}

public class TapProfile
{
    public TapRegisterRow Summary { get; set; } = new();
    public string? Email { get; set; }
    public decimal OpeningBalance { get; set; }
    public decimal OpeningBalancePaid { get; set; }
    public string? MeterSerial { get; set; }
    public int HouseholdId { get; set; }
    public int CompoundId { get; set; }
    public List<BillRow> Bills { get; set; } = [];
    public List<PaymentRow> Payments { get; set; } = [];
    public List<EventRow> Events { get; set; } = [];
}

public class BillRow
{
    public int BillId { get; set; }
    public int ReadingId { get; set; }
    public string TapId { get; set; } = "";
    public string Period { get; set; } = "";
    public int PreviousReading { get; set; }
    public int CurrentReading { get; set; }
    public int Units { get; set; }
    public decimal Rate { get; set; }
    public decimal Amount { get; set; }
    public decimal AmountPaid { get; set; }
    public decimal Balance { get; set; }
    public DateTime DueDate { get; set; }
    public string PaymentStatus { get; set; } = "";
    public string ReadBy { get; set; } = "";
    public DateTime ReadAt { get; set; }
}

public class PaymentRow
{
    public int PaymentId { get; set; }
    public int ReceiptNo { get; set; }
    public string TapId { get; set; } = "";
    public string PaymentType { get; set; } = "";
    public decimal Amount { get; set; }
    public DateTime PaidOn { get; set; }
    public string Method { get; set; } = "";
    public string? Reference { get; set; }
    public string ReceivedBy { get; set; } = "";
    public int? ReversesPaymentId { get; set; }
    public bool Reversed { get; set; }
}

public class EventRow
{
    public string Kind { get; set; } = "";          // disconnected | reconnected | transferred | meter_replaced
    public DateTime OnDate { get; set; }
    public string Detail { get; set; } = "";
    public string RecordedBy { get; set; } = "";
}

public class NextReadingInfo
{
    public string TapId { get; set; } = "";
    public int MeterId { get; set; }
    public int PreviousReading { get; set; }
    public string HouseholdName { get; set; } = "";
    public string CompoundNo { get; set; } = "";
    public string CompoundName { get; set; } = "";
    public string Kabilo { get; set; } = "";
    public string ConnectionStatus { get; set; } = "";
    public decimal Rate { get; set; }
    public bool AlreadyRead { get; set; }
}

public class ReadingListRow
{
    public string TapId { get; set; } = "";
    public string HouseholdName { get; set; } = "";
    public string CompoundNo { get; set; } = "";
    public string CompoundName { get; set; } = "";
    public string Kabilo { get; set; } = "";
    public string ConnectionStatus { get; set; } = "";
    public bool Read { get; set; }
    public bool Skipped { get; set; }
}

public class PeriodRow
{
    public string Period { get; set; } = "";
    public decimal RatePerUnit { get; set; }
    public DateTime BillDueDate { get; set; }
    public DateTime OpenedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public int TapsTotal { get; set; }
    public int TapsRead { get; set; }
}

public class PaymentResult
{
    public int PaymentId { get; set; }
    public int ReceiptNo { get; set; }
    public decimal Amount { get; set; }
    public decimal AppliedToOpening { get; set; }
    public List<AllocationLine> Allocations { get; set; } = [];
    public decimal BalanceAfter { get; set; }
}

public class AllocationLine
{
    public string Period { get; set; } = "";
    public decimal Amount { get; set; }
}

public class DueForDisconnectionRow
{
    public string Kabilo { get; set; } = "";
    public string CompoundNo { get; set; } = "";
    public string CompoundName { get; set; } = "";
    public string HouseholdName { get; set; } = "";
    public string TapNumber { get; set; } = "";
    public int ConsecutiveUnpaidMonths { get; set; }
    public decimal Outstanding { get; set; }
    public string UnpaidMonths { get; set; } = "";   // e.g. "2026-07 D150, 2026-08 D200, 2026-09 D180"
}

public class DashboardData
{
    public string Period { get; set; } = "";
    public string? Kabilo { get; set; }
    public int TapsRegistered { get; set; }
    public int MetersRead { get; set; }
    public int MetersRemaining { get; set; }
    public long TotalUnits { get; set; }
    public decimal Billed { get; set; }
    public decimal Collected { get; set; }
    public decimal Outstanding { get; set; }
    public int HouseholdsPaid { get; set; }
    public int HouseholdsOwing { get; set; }
    public int DueForDisconnection { get; set; }
    public int Disconnected { get; set; }
    public int ReconnectedThisMonth { get; set; }
    public decimal ReconnectionFeesCollected { get; set; }
}

public class MyCollectionLine
{
    public int ReceiptNo { get; set; }
    public DateTime PaidOn { get; set; }
    public string TapId { get; set; } = "";
    public string HouseholdName { get; set; } = "";
    public string CompoundName { get; set; } = "";
    public string Method { get; set; } = "";
    public decimal Amount { get; set; }
    public bool IsReversal { get; set; }
    public bool Reversed { get; set; }          // this payment was later reversed, so it no longer counts
}

public class MyMethodTotal
{
    public string Method { get; set; } = "";
    public decimal Amount { get; set; }
    public int Count { get; set; }
}

/// <summary>What one member collected in a month: their own receipts only.</summary>
public class MyCollections
{
    public string Period { get; set; } = "";
    public decimal Total { get; set; }
    public int Count { get; set; }
    public List<MyMethodTotal> ByMethod { get; set; } = [];
    public List<MyCollectionLine> Lines { get; set; } = [];
}

public class PaymentReportLine
{
    public string Kabilo { get; set; } = "";
    public int ReceiptNo { get; set; }
    public DateTime PaidOn { get; set; }
    public string TapId { get; set; } = "";
    public string HouseholdName { get; set; } = "";
    public string CompoundNo { get; set; } = "";
    public string CompoundName { get; set; } = "";
    public string PaymentType { get; set; } = "";
    public string Method { get; set; } = "";
    public decimal Amount { get; set; }          // negative for a reversal
    public string ReceivedBy { get; set; } = "";
}

public class ImportReport
{
    public bool Committed { get; set; }
    public int Rows { get; set; }
    public int NewCompounds { get; set; }
    public int NewHouseholds { get; set; }
    public int NewTaps { get; set; }
    public List<string> Problems { get; set; } = [];
}
