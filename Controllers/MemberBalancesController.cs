using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Splitbill.Data;
using Splitbill.Models;
using Splitbill.Services;
using Splitbill.ViewModels;

namespace Splitbill.Controllers;

[Authorize(Roles = $"{DatabaseSeeder.AdminRole},{DatabaseSeeder.ModeratorRole}")]
public sealed class MemberBalancesController(
    UserManager<ApplicationUser> userManager,
    IMemberBalanceService balanceService,
    IPaymentProofStorageService proofStorage,
    IStringLocalizer<SharedResource> localizer) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(string? search, string? filter, long? focusRequest, CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User)!;
        var isAdmin = User.IsInRole(DatabaseSeeder.AdminRole);
        var overview = await balanceService.GetOverviewAsync(userId, isAdmin, search, filter, cancellationToken);

        return View(new MemberBalancesIndexViewModel
        {
            Search = search?.Trim(),
            Filter = filter?.Trim(),
            IsAdmin = isAdmin,
            TotalOutstandingBalance = overview.TotalOutstandingBalance,
            MembersWithOutstandingCount = overview.MembersWithOutstandingCount,
            TotalActiveBillsCount = overview.TotalActiveBillsCount,
            PendingConfirmationCount = overview.PendingConfirmationCount,
            FocusRequestId = focusRequest,
            Members = this.Paginate(overview.Members, "page"),
            PendingRequests = this.Paginate(overview.PendingRequests, "pendingPage")
        });
    }

    [HttpGet]
    public async Task<IActionResult> Details(string id, CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User)!;
        var isAdmin = User.IsInRole(DatabaseSeeder.AdminRole);
        var detail = await balanceService.GetMemberDetailAsync(id, userId, isAdmin, cancellationToken);
        if (detail is null) return NotFound();

        return View(new MemberBalanceDetailViewModel
        {
            Detail = detail,
            CashForm = new RecordCashPaymentViewModel
            {
                MemberUserId = detail.MemberUserId,
                CurrencyCode = detail.AvailableCurrencies.FirstOrDefault() ?? detail.PrimaryCurrencyCode,
                ReceivedDate = DateOnly.FromDateTime(DateTimeOffset.Now.LocalDateTime)
            },
            PagedOutstandingBills = this.Paginate(detail.OutstandingBills, "billsPage"),
            PagedHistory = this.Paginate(detail.PaymentHistory, "historyPage")
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> PreviewAllocation(FifoPreviewInput input, CancellationToken cancellationToken)
    {
        Response.Headers["Cache-Control"] = "no-store";
        Response.Headers["Pragma"] = "no-cache";

        var userId = userManager.GetUserId(User)!;
        var isAdmin = User.IsInRole(DatabaseSeeder.AdminRole);
        var preview = await balanceService.PreviewAllocationAsync(
            input.MemberUserId, input.Amount, input.CurrencyCode, input.RequestId, userId, isAdmin, cancellationToken);

        if (!preview.Succeeded || preview.Plan is null)
        {
            var errorText = preview.ErrorKey is { } key ? localizer[key].Value : localizer["InvalidPaymentAmount"].Value;
            return Json(new
            {
                succeeded = false,
                errorMessage = errorText,
                amountDiffersFromAi = preview.AmountDiffersFromAi,
                aiExtractedAmountText = preview.AiExtractedAmount.HasValue ? FormatMoney(preview.AiExtractedAmount.Value, preview.CurrencyCode) : null
            });
        }

        var plan = preview.Plan;
        var currencyLabel = CurrencyLabel(preview.CurrencyCode);
        return Json(new
        {
            succeeded = true,
            currencyCode = preview.CurrencyCode,
            currencyLabel,
            amountDiffersFromAi = preview.AmountDiffersFromAi,
            aiExtractedAmountText = preview.AiExtractedAmount.HasValue ? FormatMoney(preview.AiExtractedAmount.Value, preview.CurrencyCode) : null,
            totalOutstandingBeforeText = FormatMoney(plan.TotalOutstandingBefore, preview.CurrencyCode),
            totalAllocatedText = FormatMoney(plan.TotalAllocated, preview.CurrencyCode),
            remainingOutstandingAfterText = FormatMoney(plan.RemainingOutstandingAfter, preview.CurrencyCode),
            excessAmountText = FormatMoney(plan.ExcessAmount, preview.CurrencyCode),
            isOverpayment = plan.IsOverpayment,
            cappedAmountInvariant = plan.TotalOutstandingBefore.ToString("0.##", CultureInfo.InvariantCulture),
            items = plan.Items.Select((item, idx) => new
            {
                order = idx + 1,
                item.TransactionId,
                item.TransactionNumber,
                item.MerchantName,
                effectiveDateText = item.EffectiveDate.ToString("dd MMM yyyy", CultureInfo.CurrentUICulture),
                originalAmountText = FormatMoney(item.OriginalAmount, preview.CurrencyCode),
                paidBeforeText = FormatMoney(item.PaidBefore, preview.CurrencyCode),
                remainingBeforeText = FormatMoney(item.RemainingBefore, preview.CurrencyCode),
                allocatedAmountText = FormatMoney(item.AllocatedAmount, preview.CurrencyCode),
                paidAfterText = FormatMoney(item.PaidAfter, preview.CurrencyCode),
                remainingAfterText = FormatMoney(item.RemainingAfter, preview.CurrencyCode),
                statusBefore = item.StatusBefore.ToString(),
                statusAfter = item.StatusAfter.ToString(),
                statusAfterLabel = localizer[item.StatusAfter.ToString()].Value,
                statusAfterCss = item.StatusAfter.ToString().ToLowerInvariant(),
                isAffected = item.AllocatedAmount > 0m
            })
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(ConfirmConsolidatedPaymentViewModel model, string? returnUrl, CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User)!;
        var isAdmin = User.IsInRole(DatabaseSeeder.AdminRole);
        var result = await balanceService.ConfirmRequestAsync(
            new ConfirmConsolidatedRequestInput(
                model.RequestId,
                model.ExpectedRowVersion,
                model.FinalAmount,
                model.OverpaymentHandling,
                model.AllowDuplicateConfirmation,
                model.Note),
            userId,
            isAdmin,
            cancellationToken);

        TempData[result.Succeeded ? "Success" : "Error"] = FormatActionMessage(result);
        return SafeReturnRedirect(returnUrl);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(RejectConsolidatedPaymentViewModel model, string? returnUrl, CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User)!;
        var isAdmin = User.IsInRole(DatabaseSeeder.AdminRole);
        var result = await balanceService.RejectRequestAsync(
            model.RequestId,
            model.ExpectedRowVersion,
            model.Reason,
            userId,
            isAdmin,
            cancellationToken);

        TempData[result.Succeeded ? "Success" : "Error"] = FormatActionMessage(result);
        return SafeReturnRedirect(returnUrl);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> RecordCash(RecordCashPaymentViewModel model, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(model.MemberUserId)) return NotFound();
        var userId = userManager.GetUserId(User)!;
        var isAdmin = User.IsInRole(DatabaseSeeder.AdminRole);
        var result = await balanceService.RecordCashPaymentAsync(
            new RecordCashPaymentInput(
                model.MemberUserId,
                model.Amount,
                model.ReceivedDate,
                string.IsNullOrWhiteSpace(model.CurrencyCode) ? "IDR" : model.CurrencyCode.Trim().ToUpperInvariant(),
                model.OverpaymentHandling,
                model.Note),
            userId,
            isAdmin,
            cancellationToken);

        if (!result.Succeeded && result.MessageKey == "MemberNotFound") return NotFound();
        TempData[result.Succeeded ? "Success" : "Error"] = FormatActionMessage(result, model.CurrencyCode);
        return RedirectToAction(nameof(Details), new { id = model.MemberUserId });
    }

    [HttpGet]
    public async Task<IActionResult> Proof(long id, CancellationToken cancellationToken)
    {
        var userId = userManager.GetUserId(User)!;
        var isAdmin = User.IsInRole(DatabaseSeeder.AdminRole);
        var request = await balanceService.GetAuthorizedProofRequestAsync(
            id, userId, isAdmin, memberSelfOnly: false, cancellationToken);
        if (request is null || string.IsNullOrWhiteSpace(request.ProofFileName)) return NotFound();

        var path = proofStorage.GetPath(request.ProofFileName);
        if (!System.IO.File.Exists(path)) return NotFound();

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Cache-Control"] = "no-store";
        return PhysicalFile(path, SafeProofContentType(request.ProofContentType), enableRangeProcessing: true);
    }

    private string FormatActionMessage(ConsolidatedPaymentActionResult result, string? currencyCode = "IDR")
    {
        if (result.MessageKey == "OverpaymentRequiresDecision" &&
            result.AvailableOutstanding.HasValue &&
            result.ExcessAmount.HasValue)
        {
            return localizer[
                "OverpaymentRequiresDecisionWithAmounts",
                FormatMoney(result.AvailableOutstanding.Value, currencyCode),
                FormatMoney(result.ExcessAmount.Value, currencyCode)].Value;
        }
        return result.MessageKey is { } key ? localizer[key].Value : result.Message;
    }

    private IActionResult SafeReturnRedirect(string? returnUrl) =>
        !string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl)
            ? LocalRedirect(returnUrl)
            : RedirectToAction(nameof(Index));

    private static string CurrencyLabel(string? currencyCode) =>
        string.IsNullOrWhiteSpace(currencyCode) || string.Equals(currencyCode, "IDR", StringComparison.OrdinalIgnoreCase)
            ? "Rp"
            : currencyCode.Trim().ToUpperInvariant();

    private static string FormatMoney(decimal amount, string? currencyCode)
    {
        var label = CurrencyLabel(currencyCode);
        var format = string.Equals(label, "Rp", StringComparison.OrdinalIgnoreCase) && decimal.Truncate(amount) == amount ? "N0" : "N2";
        return $"{label} {amount.ToString(format, CultureInfo.CurrentUICulture)}";
    }

    private static string SafeProofContentType(string? contentType) =>
        contentType?.ToLowerInvariant() switch
        {
            "image/jpeg" or "image/png" or "image/webp" => contentType.ToLowerInvariant(),
            _ => "application/octet-stream"
        };
}
