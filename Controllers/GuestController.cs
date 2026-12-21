using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Splitbill.Data;
using Splitbill.Models;
using Splitbill.Services;
using Splitbill.ViewModels;

namespace Splitbill.Controllers;

[AllowAnonymous]
[EnableRateLimiting("GuestAccess")]
public sealed class GuestController(
    IGuestAccessService guestAccess,
    IGuestTransactionAccessService transactionAccess,
    ISplitBillCalculator calculator,
    IWebHostEnvironment environment,
    ApplicationDbContext? db = null,
    IStringLocalizer<SharedResource>? localizer = null) : Controller
{
    private const int MaxOpenMismatchReportsPerTransaction = 10;

    [HttpGet("/g/my-bill/{token}", Name = "guest-my-bill")]
    public async Task<IActionResult> MyBill(string token, CancellationToken cancellationToken)
    {
        var context = await guestAccess.ResolveAsync(token, true, cancellationToken);
        if (context is null) return GuestNotFound();
        SetPrivateHeaders();
        return View("MyBill", BuildModel(context.Transaction, token, false, context.Participant.Id, context.Participant.Name, false));
    }

    [HttpGet("/g/transaction/{token}", Name = "guest-transaction")]
    public async Task<IActionResult> Transaction(string token, CancellationToken cancellationToken)
    {
        var transactionContext = await transactionAccess.ResolveAsync(token, true, cancellationToken);
        if (transactionContext is not null)
        {
            SetPrivateHeaders();
            return View("Transaction", BuildModel(transactionContext.Transaction, token, true, null, null, true));
        }
        var context = await guestAccess.ResolveAsync(token, true, cancellationToken);
        if (context is null) return GuestNotFound();
        SetPrivateHeaders();
        return View("Transaction", BuildModel(context.Transaction, token, true, context.Participant.Id, context.Participant.Name, false));
    }

    [HttpPost("/g/report-mismatch/{token}"), ValidateAntiForgeryToken]
    public async Task<IActionResult> ReportMismatch(
        string token,
        string? message,
        string? reporterName,
        string? returnView,
        CancellationToken cancellationToken)
    {
        if (db is null) return GuestNotFound();

        BillTransaction? transaction = null;
        TransactionParticipant? participant = null;
        var isTransactionToken = false;

        var participantContext = await guestAccess.ResolveAsync(token, false, cancellationToken);
        if (participantContext is not null)
        {
            transaction = participantContext.Transaction;
            participant = participantContext.Participant;
        }
        else
        {
            var transactionContext = await transactionAccess.ResolveAsync(token, false, cancellationToken);
            if (transactionContext is not null)
            {
                transaction = transactionContext.Transaction;
                isTransactionToken = true;
            }
        }

        if (transaction is null) return GuestNotFound();

        var redirectRoute = !isTransactionToken && string.Equals(returnView, "my-bill", StringComparison.OrdinalIgnoreCase)
            ? $"/g/my-bill/{Uri.EscapeDataString(token)}"
            : $"/g/transaction/{Uri.EscapeDataString(token)}";

        var trimmedMessage = message?.Trim() ?? string.Empty;
        if (trimmedMessage.Length < 5 || trimmedMessage.Length > 500)
        {
            TempData["GuestError"] = Text("MismatchReportInvalidMessage", "Jelaskan ketidaksesuaian minimal 5 karakter (maksimal 500 karakter).");
            return LocalRedirect(redirectRoute);
        }

        var openCount = await db.BillMismatchReports
            .CountAsync(x => x.TransactionId == transaction.Id && !x.IsResolved, cancellationToken);
        if (openCount >= MaxOpenMismatchReportsPerTransaction)
        {
            TempData["GuestError"] = Text("MismatchReportLimitReached", "Batas laporan terbuka untuk transaksi ini sudah tercapai. Hubungi pembuat tagihan secara langsung.");
            return LocalRedirect(redirectRoute);
        }

        var resolvedReporterName = participant is not null
            ? participant.Name
            : string.IsNullOrWhiteSpace(reporterName)
                ? Text("GuestParticipantDefault", "Tamu")
                : reporterName.Trim()[..Math.Min(100, reporterName.Trim().Length)];

        var now = DateTimeOffset.UtcNow;
        var report = new BillMismatchReport
        {
            TransactionId = transaction.Id,
            ParticipantId = participant?.Id,
            ReporterName = resolvedReporterName,
            Message = trimmedMessage,
            IsResolved = false,
            CreatedAt = now
        };
        db.BillMismatchReports.Add(report);
        db.UserNotifications.Add(new UserNotification
        {
            UserId = transaction.UploadedByUserId,
            ParticipantId = participant?.Id,
            BillMismatchReport = report,
            Type = NotificationType.BillMismatchReported,
            IsRead = false,
            CreatedAt = now
        });
        await db.SaveChangesAsync(cancellationToken);

        TempData["GuestSuccess"] = Text("MismatchReportSubmitted", "Laporan ketidaksesuaian telah dikirim ke pembuat tagihan. Tagihan tidak diubah otomatis.");
        return LocalRedirect(redirectRoute);
    }

    [HttpGet("/g/receipt/{imageId:long}/{token}")]
    public async Task<IActionResult> Receipt(long imageId, string token, CancellationToken cancellationToken)
    {
        var transactionContext = await transactionAccess.ResolveAsync(token, false, cancellationToken);
        var transaction = transactionContext?.Transaction;
        if (transaction is null)
        {
            var participantContext = await guestAccess.ResolveAsync(token, false, cancellationToken);
            transaction = participantContext?.Transaction;
        }
        if (transaction is null) return GuestNotFound();
        var image = transaction.ReceiptImages.FirstOrDefault(x => x.Id == imageId);
        if (image is null) return GuestNotFound();
        var fileName = Path.GetFileName(image.FileName);
        var path = Path.Combine(environment.ContentRootPath, "App_Data", "receipts", fileName);
        if (!System.IO.File.Exists(path)) return GuestNotFound();
        SetPrivateHeaders(); Response.Headers["X-Content-Type-Options"] = "nosniff";
        return PhysicalFile(path, string.IsNullOrWhiteSpace(image.ContentType) ? "image/jpeg" : image.ContentType, enableRangeProcessing: true);
    }

    private GuestBillViewModel BuildModel(BillTransaction tx, string token, bool whole, long? guestParticipantId, string? guestParticipantName, bool isTransactionToken)
    {
        var breakdowns = calculator.BuildParticipantBreakdowns(tx).ToDictionary(x => x.ParticipantId);
        var items = tx.Items.OrderBy(x => x.LineNumber).Select(x => new GuestItemViewModel(x.Name, x.Quantity, x.TotalPrice)).ToList();
        var participants = (whole ? tx.Participants : tx.Participants.Where(x => x.Id == guestParticipantId)).OrderBy(x => x.Name).Select(p =>
        {
            breakdowns.TryGetValue(p.Id, out var b);
            var participantItems = b?.Items.Select(i => new GuestItemViewModel(i.Name, i.QuantityShare, i.ParticipantAmount)).ToList() ?? [];
            return new GuestParticipantViewModel(p.Name, p.Amount, p.PaymentStatus, participantItems);
        }).ToList();
        var receiptUrls = tx.ReceiptImages.OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Select(x => Url.Action(nameof(Receipt), new { imageId = x.Id, token }) ?? string.Empty).ToList();
        if (receiptUrls.Count == 0 && !string.IsNullOrWhiteSpace(tx.ReceiptImagePath)) receiptUrls.Add($"/g/receipt/0/{Uri.EscapeDataString(token)}");
        return new GuestBillViewModel
        {
            Token = token, WholeTransaction = whole, IsTransactionToken = isTransactionToken, HasPersonalView = !isTransactionToken, MerchantName = tx.MerchantName, TransactionNumber = tx.TransactionNumber, TransactionDate = tx.TransactionDate,
            Status = tx.Status, CurrencyCode = tx.CurrencyCode, ReportingCurrencyCode = tx.ReportingCurrencyCode, ExchangeRateToReporting = tx.ExchangeRateToReporting,
            ExchangeRateEffectiveDate = tx.ExchangeRateEffectiveDate, ExchangeRateSource = tx.ExchangeRateSource, Subtotal = tx.Subtotal, Discount = tx.Discount,
            Tax = tx.Tax, ServiceCharge = tx.ServiceCharge, GrandTotal = tx.GrandTotal, Items = items, Participants = participants, ReceiptImageUrls = receiptUrls,
            PickupPerson = tx.PickupAssignment?.SelectedUser?.DisplayName ?? tx.Participants.FirstOrDefault(x => x.Id == tx.PickupAssignment?.SelectedParticipantId)?.Name,
            GuestParticipantName = guestParticipantName,
            CanReportMismatch = db is not null && tx.Status != TransactionStatus.Draft
        };
    }

    private string Text(string key, string fallback) => localizer is null ? fallback : localizer[key].Value;
    private IActionResult GuestNotFound() => NotFound();
    private void SetPrivateHeaders()
    {
        Response.Headers["Cache-Control"] = "no-store"; Response.Headers["Pragma"] = "no-cache"; Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
