using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Http;
using Splitbill.Models;
using Splitbill.Services;

namespace Splitbill.ViewModels;

public sealed class MemberBalancesIndexViewModel
{
    public string? Search { get; set; }
    public string? Filter { get; set; }
    public bool IsAdmin { get; set; }
    public decimal TotalOutstandingBalance { get; set; }
    public int MembersWithOutstandingCount { get; set; }
    public int TotalActiveBillsCount { get; set; }
    public int PendingConfirmationCount { get; set; }
    public long? FocusRequestId { get; set; }
    public List<MemberBalanceOverviewItem> Members { get; set; } = [];
    public List<PendingConsolidatedRequestItem> PendingRequests { get; set; } = [];
}

public sealed class MemberBalanceDetailViewModel
{
    public MemberBalanceDetailResult Detail { get; set; } = null!;
    public RecordCashPaymentViewModel CashForm { get; set; } = new();
    public List<MemberOutstandingBillItem> PagedOutstandingBills { get; set; } = [];
    public List<ConsolidatedPaymentHistoryItem> PagedHistory { get; set; } = [];
}

public sealed class FifoPreviewInput
{
    public string MemberUserId { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string? CurrencyCode { get; set; }
    public long? RequestId { get; set; }
}

public sealed class ConfirmConsolidatedPaymentViewModel
{
    public long RequestId { get; set; }
    public int ExpectedRowVersion { get; set; }
    public decimal FinalAmount { get; set; }
    public OverpaymentHandling OverpaymentHandling { get; set; } = OverpaymentHandling.None;
    public bool AllowDuplicateConfirmation { get; set; }
    [MaxLength(500)] public string? Note { get; set; }
}

public sealed class RejectConsolidatedPaymentViewModel
{
    public long RequestId { get; set; }
    public int ExpectedRowVersion { get; set; }
    [MaxLength(500)] public string? Reason { get; set; }
}

public sealed class RecordCashPaymentViewModel
{
    public string MemberUserId { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public DateOnly ReceivedDate { get; set; } = DateOnly.FromDateTime(DateTime.Now);
    [MaxLength(3)] public string CurrencyCode { get; set; } = "IDR";
    public OverpaymentHandling OverpaymentHandling { get; set; } = OverpaymentHandling.None;
    [MaxLength(500)] public string? Note { get; set; }
}

public sealed class ConsolidatedPaymentUploadViewModel
{
    [Required] public IFormFile? ProofImage { get; set; }
    [MaxLength(3)] public string? CurrencyCode { get; set; }
    [MaxLength(500)] public string? Note { get; set; }
}
