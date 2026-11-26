using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Splitbill.Data;
using Splitbill.Models;

namespace Splitbill.Services;

public sealed record MemberBalanceOverviewItem(
    string MemberUserId,
    string DisplayName,
    string UserName,
    string? Email,
    string CurrencyCode,
    int ActiveBillCount,
    decimal OriginalTotalBilled,
    decimal PaidTotal,
    decimal OutstandingBalance,
    DateOnly? OldestOutstandingDate,
    int? OldestOutstandingAgeDays,
    int PendingProofCount,
    bool HasMixedCurrencies,
    IReadOnlyDictionary<string, decimal> OutstandingByCurrency);

public sealed record PendingConsolidatedRequestItem(
    long RequestId,
    string MemberUserId,
    string MemberDisplayName,
    string MemberUserName,
    string CurrencyCode,
    DateTimeOffset SubmittedAt,
    DateOnly PaymentDate,
    bool HasProof,
    string? ProofOriginalFileName,
    AiExtractionStatus AiExtractionStatus,
    decimal? AiExtractedAmount,
    string? AiExtractedCurrency,
    decimal? AiConfidence,
    bool AiNeedsReview,
    string? AiReferenceNumber,
    IReadOnlyList<string> AiWarnings,
    string? AiErrorMessage,
    bool IsDuplicateProofFlagged,
    long? DuplicateOfRequestId,
    string? Note,
    int RowVersion,
    decimal MemberOutstandingBalance,
    FifoAllocationPlan? InitialPreview);

public sealed record MemberBalanceOverviewResult(
    decimal TotalOutstandingBalance,
    int MembersWithOutstandingCount,
    int TotalActiveBillsCount,
    int PendingConfirmationCount,
    IReadOnlyList<MemberBalanceOverviewItem> Members,
    IReadOnlyList<PendingConsolidatedRequestItem> PendingRequests);

public sealed record MemberOutstandingBillItem(
    long ParticipantId,
    long TransactionId,
    string TransactionNumber,
    string MerchantName,
    DateOnly EffectiveDate,
    DateTimeOffset CreatedAt,
    int AgeDays,
    string CurrencyCode,
    decimal OriginalAmount,
    decimal PaidAmount,
    decimal RemainingAmount,
    ParticipantPaymentStatus PaymentStatus,
    string? UploaderDisplayName);

public sealed record ConsolidatedAllocationDetailItem(
    long ParticipantId,
    long TransactionId,
    string TransactionNumber,
    string MerchantName,
    DateOnly EffectiveDate,
    int AllocationOrder,
    decimal AllocatedAmount,
    decimal RemainingAfter,
    ParticipantPaymentStatus StatusBefore,
    ParticipantPaymentStatus StatusAfter);

public sealed record ConsolidatedPaymentHistoryItem(
    long RequestId,
    ConsolidatedPaymentType PaymentType,
    ConsolidatedPaymentStatus Status,
    string CurrencyCode,
    DateOnly PaymentDate,
    DateTimeOffset SubmittedAt,
    DateTimeOffset? ResolvedAt,
    decimal? AiExtractedAmount,
    decimal? RequestedFinalAmount,
    decimal? ConfirmedAmount,
    decimal OverpaymentExcessAmount,
    string? OverpaymentDecision,
    bool WasAmountManuallyAdjusted,
    AiExtractionStatus AiExtractionStatus,
    decimal? AiConfidence,
    bool IsDuplicateProofFlagged,
    string? ResolverDisplayName,
    bool HasProof,
    string? ProofOriginalFileName,
    string? Note,
    string? RejectionReason,
    IReadOnlyList<ConsolidatedAllocationDetailItem> Allocations);

public sealed record MemberBalanceDetailResult(
    string MemberUserId,
    string DisplayName,
    string UserName,
    string? Email,
    string PrimaryCurrencyCode,
    decimal OriginalTotalBilled,
    decimal PaidTotal,
    decimal OutstandingBalance,
    int ActiveBillCount,
    int PendingProofCount,
    IReadOnlyList<string> AvailableCurrencies,
    IReadOnlyList<MemberOutstandingBillItem> OutstandingBills,
    IReadOnlyList<PendingConsolidatedRequestItem> PendingRequests,
    IReadOnlyList<ConsolidatedPaymentHistoryItem> PaymentHistory);

public sealed record FifoAllocationPreviewResult(
    bool Succeeded,
    string? ErrorKey,
    string CurrencyCode,
    bool AmountDiffersFromAi,
    decimal? AiExtractedAmount,
    FifoAllocationPlan? Plan);

public sealed record ConfirmConsolidatedRequestInput(
    long RequestId,
    int ExpectedRowVersion,
    decimal FinalAmount,
    OverpaymentHandling OverpaymentHandling = OverpaymentHandling.None,
    bool AllowDuplicateConfirmation = false,
    string? Note = null);

public sealed record RecordCashPaymentInput(
    string MemberUserId,
    decimal Amount,
    DateOnly ReceivedDate,
    string CurrencyCode = "IDR",
    OverpaymentHandling OverpaymentHandling = OverpaymentHandling.None,
    string? Note = null);

public sealed record ConsolidatedPaymentActionResult(
    bool Succeeded,
    string Message,
    string? MessageKey = null,
    long? RequestId = null,
    decimal? ExcessAmount = null,
    decimal? AvailableOutstanding = null,
    FifoAllocationPlan? Plan = null);

public interface IMemberBalanceService
{
    Task<MemberBalanceOverviewResult> GetOverviewAsync(
        string currentUserId,
        bool isAdmin,
        string? search = null,
        string? filter = null,
        CancellationToken cancellationToken = default);

    Task<MemberBalanceDetailResult?> GetMemberDetailAsync(
        string memberUserId,
        string currentUserId,
        bool isAdmin,
        CancellationToken cancellationToken = default);

    Task<FifoAllocationPreviewResult> PreviewAllocationAsync(
        string memberUserId,
        decimal amount,
        string? currencyCode,
        long? requestId,
        string currentUserId,
        bool isAdmin,
        CancellationToken cancellationToken = default);

    Task<ConsolidatedPaymentActionResult> SubmitConsolidatedProofAsync(
        string memberUserId,
        StoredPaymentProof proof,
        string? currencyCode = null,
        string? note = null,
        CancellationToken cancellationToken = default);

    Task<ConsolidatedPaymentActionResult> ConfirmRequestAsync(
        ConfirmConsolidatedRequestInput input,
        string actorUserId,
        bool isAdmin,
        CancellationToken cancellationToken = default);

    Task<ConsolidatedPaymentActionResult> RejectRequestAsync(
        long requestId,
        int expectedRowVersion,
        string? reason,
        string actorUserId,
        bool isAdmin,
        CancellationToken cancellationToken = default);

    Task<ConsolidatedPaymentActionResult> RecordCashPaymentAsync(
        RecordCashPaymentInput input,
        string actorUserId,
        bool isAdmin,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ConsolidatedPaymentHistoryItem>> GetMemberConsolidatedRequestsAsync(
        string memberUserId,
        CancellationToken cancellationToken = default);

    Task<ConsolidatedPaymentRequest?> GetAuthorizedProofRequestAsync(
        long requestId,
        string currentUserId,
        bool isAdmin,
        bool memberSelfOnly,
        CancellationToken cancellationToken = default);
}

public sealed class MemberBalanceService(
    ApplicationDbContext db,
    ISplitBillCalculator calculator,
    IPaymentProofStorageService? proofStorage = null,
    IAiPaymentProofService? aiPaymentProofService = null,
    IWebPushOutboxService? webPushOutbox = null,
    ISharePointNotificationOutboxService? sharePointNotifications = null) : IMemberBalanceService
{
    private const decimal MaxPaymentAmount = 1_000_000_000m;
    private const decimal LowConfidenceThreshold = 0.75m;

    public async Task<MemberBalanceOverviewResult> GetOverviewAsync(
        string currentUserId,
        bool isAdmin,
        string? search = null,
        string? filter = null,
        CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(DateTimeOffset.Now.LocalDateTime);
        var scopedTransactions = await LoadScopedTransactionsQuery(currentUserId, isAdmin)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var linkedParticipants = scopedTransactions
            .SelectMany(tx => tx.Participants.Where(p => p.AccountLink is not null).Select(p => (Transaction: tx, Participant: p)))
            .ToList();

        var allPendingRequests = (await db.ConsolidatedPaymentRequests.AsNoTracking()
                .Where(x => x.Status == ConsolidatedPaymentStatus.Pending)
                .Include(x => x.MemberUser)
                .ToListAsync(cancellationToken))
            .OrderBy(x => x.SubmittedAt)
            .ThenBy(x => x.Id)
            .ToList();

        var participantGroups = linkedParticipants
            .GroupBy(x => x.Participant.AccountLink!.UserId, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.ToList(), StringComparer.Ordinal);

        var candidateUserIds = participantGroups.Keys
            .Concat(isAdmin ? allPendingRequests.Select(x => x.MemberUserId) : [])
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var users = candidateUserIds.Count == 0
            ? new Dictionary<string, ApplicationUser>(StringComparer.Ordinal)
            : await db.Users.AsNoTracking()
                .Where(x => candidateUserIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, StringComparer.Ordinal, cancellationToken);

        // Moderator only sees pending requests for members who currently have an outstanding bill in Moderator's scope.
        var scopedPendingRequests = allPendingRequests
            .Where(req =>
            {
                if (isAdmin) return true;
                if (!participantGroups.TryGetValue(req.MemberUserId, out var memberEntries)) return false;
                return memberEntries.Any(e =>
                    e.Participant.RemainingAmount > 0m &&
                    string.Equals(e.Transaction.CurrencyCode, req.CurrencyCode, StringComparison.OrdinalIgnoreCase));
            })
            .ToList();

        var pendingByMember = scopedPendingRequests
            .GroupBy(x => x.MemberUserId, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.Ordinal);

        var allMemberRows = new List<MemberBalanceOverviewItem>(candidateUserIds.Count);
        foreach (var memberUserId in candidateUserIds)
        {
            if (!users.TryGetValue(memberUserId, out var user)) continue;
            var entries = participantGroups.GetValueOrDefault(memberUserId) ?? [];
            var activeEntries = entries.Where(x => x.Participant.RemainingAmount > 0m).ToList();
            var currencies = entries.Select(x => NormalizeCurrency(x.Transaction.CurrencyCode)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var primaryCurrency = currencies.Count == 1 ? currencies[0] : "IDR";
            var hasMixed = currencies.Count > 1;

            var billed = Math.Round(entries.Sum(x => hasMixed ? ToReporting(x.Transaction, x.Participant.Amount) : x.Participant.Amount), 2, MidpointRounding.AwayFromZero);
            var paid = Math.Round(entries.Sum(x => hasMixed ? ToReporting(x.Transaction, x.Participant.EffectivePaidAmount) : x.Participant.EffectivePaidAmount), 2, MidpointRounding.AwayFromZero);
            var outstanding = Math.Round(activeEntries.Sum(x => hasMixed ? ToReporting(x.Transaction, x.Participant.RemainingAmount) : x.Participant.RemainingAmount), 2, MidpointRounding.AwayFromZero);

            DateOnly? oldestDate = activeEntries.Count == 0
                ? null
                : activeEntries.Min(x => EffectiveDate(x.Transaction));
            int? oldestAge = oldestDate.HasValue
                ? Math.Max(0, today.DayNumber - oldestDate.Value.DayNumber)
                : null;

            var byCurrency = activeEntries
                .GroupBy(x => NormalizeCurrency(x.Transaction.CurrencyCode), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => Math.Round(g.Sum(x => x.Participant.RemainingAmount), 2, MidpointRounding.AwayFromZero),
                    StringComparer.OrdinalIgnoreCase);

            var displayName = DisplayNameFor(user);
            allMemberRows.Add(new MemberBalanceOverviewItem(
                memberUserId,
                displayName,
                user.UserName ?? string.Empty,
                user.Email,
                primaryCurrency,
                activeEntries.Count,
                billed,
                paid,
                outstanding,
                oldestDate,
                oldestAge,
                pendingByMember.GetValueOrDefault(memberUserId),
                hasMixed,
                byCurrency));
        }

        var totalOutstanding = Math.Round(allMemberRows.Sum(x => x.OutstandingBalance), 2, MidpointRounding.AwayFromZero);
        var membersWithOutstanding = allMemberRows.Count(x => x.OutstandingBalance > 0m);
        var totalActiveBills = allMemberRows.Sum(x => x.ActiveBillCount);

        IEnumerable<MemberBalanceOverviewItem> filtered = allMemberRows;
        var normalizedSearch = search?.Trim();
        if (!string.IsNullOrWhiteSpace(normalizedSearch))
        {
            filtered = filtered.Where(x =>
                x.DisplayName.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase) ||
                x.UserName.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase));
        }

        filtered = filter?.Trim().ToLowerInvariant() switch
        {
            "outstanding" => filtered.Where(x => x.OutstandingBalance > 0m),
            "pending" => filtered.Where(x => x.PendingProofCount > 0),
            _ => filtered
        };

        var sortedMembers = filtered
            .OrderByDescending(x => x.OutstandingBalance)
            .ThenBy(x => x.OldestOutstandingDate ?? DateOnly.MaxValue)
            .ThenByDescending(x => x.PendingProofCount)
            .ThenBy(x => x.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var pendingItems = scopedPendingRequests.Select(req =>
        {
            var memberEntries = participantGroups.GetValueOrDefault(req.MemberUserId) ?? [];
            var matchingInputs = ToFifoInputs(memberEntries, req.CurrencyCode);
            var memberOutstanding = Math.Round(matchingInputs.Sum(x => x.OriginalAmount - Math.Clamp(x.AlreadyPaidAmount, 0m, x.OriginalAmount)), 2, MidpointRounding.AwayFromZero);
            FifoAllocationPlan? preview = req.AiExtractedAmount is > 0m && matchingInputs.Count > 0
                ? calculator.CalculateFifoAllocation(req.AiExtractedAmount.Value, matchingInputs)
                : null;
            return ToPendingItem(req, memberOutstanding, preview);
        }).ToList();

        return new MemberBalanceOverviewResult(
            totalOutstanding,
            membersWithOutstanding,
            totalActiveBills,
            pendingItems.Count,
            sortedMembers,
            pendingItems);
    }

    public async Task<MemberBalanceDetailResult?> GetMemberDetailAsync(
        string memberUserId,
        string currentUserId,
        bool isAdmin,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(memberUserId)) return null;
        var member = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == memberUserId, cancellationToken);
        if (member is null) return null;

        var scopedTransactions = await LoadScopedTransactionsQuery(currentUserId, isAdmin)
            .Where(tx => tx.Participants.Any(p => p.AccountLink != null && p.AccountLink.UserId == memberUserId))
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var hasRequests = isAdmin && await db.ConsolidatedPaymentRequests.AsNoTracking()
            .AnyAsync(x => x.MemberUserId == memberUserId, cancellationToken);

        if (!isAdmin && scopedTransactions.Count == 0)
            return null;
        if (isAdmin && scopedTransactions.Count == 0 && !hasRequests)
            return null;

        var today = DateOnly.FromDateTime(DateTimeOffset.Now.LocalDateTime);
        var memberEntries = scopedTransactions
            .SelectMany(tx => tx.Participants
                .Where(p => p.AccountLink?.UserId == memberUserId)
                .Select(p => (Transaction: tx, Participant: p)))
            .ToList();

        var currencies = memberEntries
            .Select(x => NormalizeCurrency(x.Transaction.CurrencyCode))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x == "IDR" ? 0 : 1)
            .ThenBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (currencies.Count == 0) currencies.Add("IDR");

        var hasMixed = currencies.Count > 1;
        var primaryCurrency = currencies.Count == 1 ? currencies[0] : "IDR";
        var originalTotalBilled = Math.Round(memberEntries.Sum(x => hasMixed ? ToReporting(x.Transaction, x.Participant.Amount) : x.Participant.Amount), 2, MidpointRounding.AwayFromZero);
        var paidTotal = Math.Round(memberEntries.Sum(x => hasMixed ? ToReporting(x.Transaction, x.Participant.EffectivePaidAmount) : x.Participant.EffectivePaidAmount), 2, MidpointRounding.AwayFromZero);
        var outstandingBalance = Math.Round(memberEntries.Sum(x => hasMixed ? ToReporting(x.Transaction, x.Participant.RemainingAmount) : x.Participant.RemainingAmount), 2, MidpointRounding.AwayFromZero);

        var outstandingBills = memberEntries
            .Where(x => x.Participant.RemainingAmount > 0m)
            .Select(x =>
            {
                var effectiveDate = EffectiveDate(x.Transaction);
                return new MemberOutstandingBillItem(
                    x.Participant.Id,
                    x.Transaction.Id,
                    x.Transaction.TransactionNumber,
                    x.Transaction.MerchantName,
                    effectiveDate,
                    x.Transaction.CreatedAt,
                    Math.Max(0, today.DayNumber - effectiveDate.DayNumber),
                    NormalizeCurrency(x.Transaction.CurrencyCode),
                    Math.Round(x.Participant.Amount, 2, MidpointRounding.AwayFromZero),
                    x.Participant.EffectivePaidAmount,
                    x.Participant.RemainingAmount,
                    x.Participant.PaymentStatus,
                    x.Transaction.UploadedByUser is not null ? DisplayNameFor(x.Transaction.UploadedByUser) : null);
            })
            .OrderBy(x => x.EffectiveDate)
            .ThenBy(x => x.CreatedAt)
            .ThenBy(x => x.TransactionId)
            .ThenBy(x => x.ParticipantId)
            .ToList();

        var requests = (await db.ConsolidatedPaymentRequests.AsNoTracking()
                .Where(x => x.MemberUserId == memberUserId)
                .Include(x => x.MemberUser)
                .Include(x => x.ResolvedByUser)
                .Include(x => x.Allocations).ThenInclude(a => a.Transaction)
                .ToListAsync(cancellationToken))
            .OrderByDescending(x => x.ResolvedAt ?? x.SubmittedAt)
            .ThenByDescending(x => x.Id)
            .ToList();

        var pendingRequests = requests
            .Where(x => x.Status == ConsolidatedPaymentStatus.Pending &&
                        (isAdmin || outstandingBills.Any(b => string.Equals(b.CurrencyCode, x.CurrencyCode, StringComparison.OrdinalIgnoreCase))))
            .OrderBy(x => x.SubmittedAt)
            .ThenBy(x => x.Id)
            .Select(req =>
            {
                var fifoInputs = ToFifoInputs(memberEntries, req.CurrencyCode);
                var currencyOutstanding = Math.Round(memberEntries
                    .Where(e => string.Equals(NormalizeCurrency(e.Transaction.CurrencyCode), req.CurrencyCode, StringComparison.OrdinalIgnoreCase))
                    .Sum(e => e.Participant.RemainingAmount), 2, MidpointRounding.AwayFromZero);
                FifoAllocationPlan? preview = req.AiExtractedAmount is > 0m && fifoInputs.Count > 0
                    ? calculator.CalculateFifoAllocation(req.AiExtractedAmount.Value, fifoInputs)
                    : null;
                return ToPendingItem(req, currencyOutstanding, preview);
            })
            .ToList();

        var history = requests
            .Where(x => x.Status != ConsolidatedPaymentStatus.Pending)
            .Where(req => isAdmin ||
                          string.Equals(req.ScopedToUploaderUserId, currentUserId, StringComparison.Ordinal) ||
                          req.Allocations.Any(a => a.Transaction?.UploadedByUserId == currentUserId))
            .Select(req => ToHistoryItem(req, isAdmin ? null : currentUserId))
            .ToList();

        return new MemberBalanceDetailResult(
            member.Id,
            DisplayNameFor(member),
            member.UserName ?? string.Empty,
            member.Email,
            primaryCurrency,
            originalTotalBilled,
            paidTotal,
            outstandingBalance,
            outstandingBills.Count,
            pendingRequests.Count,
            currencies,
            outstandingBills,
            pendingRequests,
            history);
    }

    public async Task<FifoAllocationPreviewResult> PreviewAllocationAsync(
        string memberUserId,
        decimal amount,
        string? currencyCode,
        long? requestId,
        string currentUserId,
        bool isAdmin,
        CancellationToken cancellationToken = default)
    {
        var normalizedCurrency = NormalizeCurrency(currencyCode);
        if (requestId.HasValue)
        {
            var req = await db.ConsolidatedPaymentRequests.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == requestId.Value && x.MemberUserId == memberUserId, cancellationToken);
            if (req is null)
                return new FifoAllocationPreviewResult(false, "ConsolidatedRequestNotFound", normalizedCurrency, false, null, null);
            if (string.IsNullOrWhiteSpace(currencyCode))
                normalizedCurrency = NormalizeCurrency(req.CurrencyCode);

            var entries = await LoadScopedMemberEntriesAsync(memberUserId, currentUserId, isAdmin, cancellationToken);
            if (!isAdmin && entries.Count == 0)
                return new FifoAllocationPreviewResult(false, "MemberNotFound", normalizedCurrency, false, null, null);

            var roundedAmount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
            if (roundedAmount <= 0m || roundedAmount > MaxPaymentAmount)
                return new FifoAllocationPreviewResult(false, "InvalidPaymentAmount", normalizedCurrency,
                    req.AiExtractedAmount.HasValue && roundedAmount != Math.Round(req.AiExtractedAmount.Value, 2, MidpointRounding.AwayFromZero),
                    req.AiExtractedAmount, null);

            var inputs = ToFifoInputs(entries, normalizedCurrency);
            if (inputs.Count == 0)
                return new FifoAllocationPreviewResult(false, "NoOutstandingBalanceToAllocate", normalizedCurrency,
                    req.AiExtractedAmount.HasValue && roundedAmount != Math.Round(req.AiExtractedAmount.Value, 2, MidpointRounding.AwayFromZero),
                    req.AiExtractedAmount, null);

            var plan = calculator.CalculateFifoAllocation(roundedAmount, inputs);
            var differs = req.AiExtractedAmount.HasValue &&
                          roundedAmount != Math.Round(req.AiExtractedAmount.Value, 2, MidpointRounding.AwayFromZero);
            return new FifoAllocationPreviewResult(true, null, normalizedCurrency, differs, req.AiExtractedAmount, plan);
        }
        else
        {
            var entries = await LoadScopedMemberEntriesAsync(memberUserId, currentUserId, isAdmin, cancellationToken);
            if (!isAdmin && entries.Count == 0)
                return new FifoAllocationPreviewResult(false, "MemberNotFound", normalizedCurrency, false, null, null);

            var roundedAmount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
            if (roundedAmount <= 0m || roundedAmount > MaxPaymentAmount)
                return new FifoAllocationPreviewResult(false, "InvalidPaymentAmount", normalizedCurrency, false, null, null);

            var inputs = ToFifoInputs(entries, normalizedCurrency);
            if (inputs.Count == 0)
                return new FifoAllocationPreviewResult(false, "NoOutstandingBalanceToAllocate", normalizedCurrency, false, null, null);

            var plan = calculator.CalculateFifoAllocation(roundedAmount, inputs);
            return new FifoAllocationPreviewResult(true, null, normalizedCurrency, false, null, plan);
        }
    }

    public async Task<ConsolidatedPaymentActionResult> SubmitConsolidatedProofAsync(
        string memberUserId,
        StoredPaymentProof proof,
        string? currencyCode = null,
        string? note = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proof);
        var member = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == memberUserId, cancellationToken);
        if (member is null)
            return Failure("Akun member tidak ditemukan.", "MemberNotFound");

        var memberParticipants = await db.TransactionParticipants
            .Include(x => x.Transaction)
            .Include(x => x.AccountLink)
            .Where(x => x.AccountLink != null && x.AccountLink.UserId == memberUserId && x.Transaction!.Status != TransactionStatus.Draft)
            .ToListAsync(cancellationToken);

        var outstandingEntries = memberParticipants
            .Where(x => x.RemainingAmount > 0m)
            .ToList();
        if (outstandingEntries.Count == 0)
            return Failure("Tidak ada tagihan outstanding untuk dibayar.", "NoOutstandingBillsForPayment");

        if (!string.IsNullOrWhiteSpace(proof.Sha256Hash))
        {
            var duplicatePending = await db.ConsolidatedPaymentRequests.AsNoTracking()
                .AnyAsync(x => x.MemberUserId == memberUserId &&
                               x.Status == ConsolidatedPaymentStatus.Pending &&
                               x.ProofSha256Hash == proof.Sha256Hash, cancellationToken);
            if (duplicatePending)
                return Failure("Bukti pembayaran yang sama sudah dalam antrean menunggu konfirmasi.", "DuplicatePendingProof");
        }

        // Run AI extraction if configured and available.
        var aiStatus = AiExtractionStatus.ManualOnly;
        decimal? aiAmount = null;
        string? aiCurrency = null;
        decimal? aiConfidence = null;
        bool aiNeedsReview = true;
        string? aiReference = null;
        string? aiWarningsJson = null;
        string? aiRawJson = null;
        string? aiError = null;

        var canRunAi = aiPaymentProofService is not null && proofStorage is not null &&
            (aiPaymentProofService is not AiReceiptService ||
             await db.AiConfigurations.AsNoTracking().AnyAsync(x => x.IsActive, cancellationToken));
        if (canRunAi)
        {
            var physicalPath = proofStorage!.GetPath(proof.FileName);
            if (File.Exists(physicalPath))
            {
                try
                {
                    await using var stream = File.OpenRead(physicalPath);
                    var (aiResult, rawResponse) = await aiPaymentProofService!.AnalyzePaymentProofAsync(
                        new ReceiptImageInput(stream, proof.ContentType), cancellationToken);
                    aiAmount = aiResult.Amount;
                    aiCurrency = aiResult.Currency;
                    aiConfidence = aiResult.Confidence;
                    aiNeedsReview = aiResult.NeedsReview;
                    aiReference = aiResult.ReferenceNumber;
                    aiWarningsJson = JsonSerializer.Serialize(aiResult.Warnings);
                    aiRawJson = rawResponse;

                    if (aiAmount is null or <= 0m)
                        aiStatus = AiExtractionStatus.Unreadable;
                    else if (aiNeedsReview || (aiConfidence ?? 0m) < LowConfidenceThreshold)
                        aiStatus = AiExtractionStatus.LowConfidence;
                    else
                        aiStatus = AiExtractionStatus.Succeeded;
                }
                catch (Exception ex) when (ex is AiServiceException or JsonException or IOException)
                {
                    aiStatus = AiExtractionStatus.Failed;
                    aiError = TrimBounded(ex.Message, 1000);
                    aiNeedsReview = true;
                    aiWarningsJson = JsonSerializer.Serialize(new[] { ex.Message });
                }
            }
        }
        else
        {
            aiWarningsJson = JsonSerializer.Serialize(new[] { "AI tidak aktif atau belum dikonfigurasi; masukkan nominal secara manual." });
        }

        var availableCurrencies = outstandingEntries
            .Select(x => NormalizeCurrency(x.Transaction!.CurrencyCode))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var selectedCurrency = !string.IsNullOrWhiteSpace(currencyCode) && availableCurrencies.Contains(NormalizeCurrency(currencyCode), StringComparer.OrdinalIgnoreCase)
            ? NormalizeCurrency(currencyCode)
            : !string.IsNullOrWhiteSpace(aiCurrency) && availableCurrencies.Contains(NormalizeCurrency(aiCurrency), StringComparer.OrdinalIgnoreCase)
                ? NormalizeCurrency(aiCurrency)
                : availableCurrencies[0];

        // Check suspicious duplicates against confirmed requests (hash) or any active/confirmed reference number.
        long? duplicateOfId = null;
        if (!string.IsNullOrWhiteSpace(proof.Sha256Hash))
        {
            duplicateOfId = await db.ConsolidatedPaymentRequests.AsNoTracking()
                .Where(x => x.Status == ConsolidatedPaymentStatus.Confirmed && x.ProofSha256Hash == proof.Sha256Hash)
                .Select(x => (long?)x.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }
        if (!duplicateOfId.HasValue && !string.IsNullOrWhiteSpace(aiReference) && aiReference.Trim().Length >= 6)
        {
            var normalizedRef = aiReference.Trim();
            duplicateOfId = await db.ConsolidatedPaymentRequests.AsNoTracking()
                .Where(x => x.Status != ConsolidatedPaymentStatus.Rejected && x.AiReferenceNumber == normalizedRef)
                .Select(x => (long?)x.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        var request = new ConsolidatedPaymentRequest
        {
            MemberUserId = memberUserId,
            UploadedByUserId = memberUserId,
            PaymentType = ConsolidatedPaymentType.TransferProof,
            Status = ConsolidatedPaymentStatus.Pending,
            CurrencyCode = selectedCurrency,
            PaymentDate = today,
            SubmittedAt = now,
            ProofFileName = proof.FileName,
            ProofOriginalFileName = proof.OriginalFileName,
            ProofContentType = proof.ContentType,
            ProofSha256Hash = proof.Sha256Hash,
            IsDuplicateProofFlagged = duplicateOfId.HasValue,
            DuplicateOfRequestId = duplicateOfId,
            AiExtractionStatus = aiStatus,
            AiExtractedAmount = aiAmount,
            AiExtractedCurrency = aiCurrency,
            AiConfidence = aiConfidence,
            AiNeedsReview = aiNeedsReview,
            AiReferenceNumber = aiReference,
            AiWarningsJson = aiWarningsJson,
            AiRawResponseJson = aiRawJson,
            AiErrorMessage = aiError,
            Note = NormalizeNote(note)
        };

        await using var scope = await db.Database.BeginTransactionAsync(cancellationToken);
        db.ConsolidatedPaymentRequests.Add(request);

        var recipientIds = await ResolveApproverRecipientIdsAsync(
            outstandingEntries.Select(x => x.Transaction!.UploadedByUserId),
            excludeUserId: memberUserId,
            cancellationToken);

        foreach (var recipientId in recipientIds)
        {
            var notification = new UserNotification
            {
                UserId = recipientId,
                ConsolidatedPaymentRequest = request,
                Type = NotificationType.ConsolidatedPaymentSubmitted,
                IsRead = false,
                CreatedAt = now
            };
            db.UserNotifications.Add(notification);
            if (webPushOutbox is not null)
                await webPushOutbox.EnqueueAsync(notification, now, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        if (sharePointNotifications is not null && recipientIds.Count > 0)
        {
            var notificationBaseUrl = outstandingEntries
                .Select(x => x.Transaction?.NotificationBaseUrl)
                .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            await sharePointNotifications.EnqueueConsolidatedPaymentSubmittedAsync(
                request, DisplayNameFor(member), recipientIds, notificationBaseUrl, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
        await scope.CommitAsync(cancellationToken);

        return new ConsolidatedPaymentActionResult(
            true,
            "Bukti pembayaran berhasil diunggah dan menunggu konfirmasi.",
            "ConsolidatedProofSubmittedSuccess",
            request.Id);
    }

    public async Task<ConsolidatedPaymentActionResult> ConfirmRequestAsync(
        ConfirmConsolidatedRequestInput input,
        string actorUserId,
        bool isAdmin,
        CancellationToken cancellationToken = default)
    {
        var enteredAmount = Math.Round(input.FinalAmount, 2, MidpointRounding.AwayFromZero);
        if (enteredAmount <= 0m || enteredAmount > MaxPaymentAmount)
            return Failure("Nominal pembayaran harus lebih dari 0.", "InvalidPaymentAmount");

        await using var scope = await db.Database.BeginTransactionAsync(cancellationToken);
        var claimed = await db.ConsolidatedPaymentRequests
            .Where(x => x.Id == input.RequestId &&
                        x.Status == ConsolidatedPaymentStatus.Pending &&
                        x.RowVersion == input.ExpectedRowVersion)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.RowVersion, x => x.RowVersion + 1), cancellationToken);
        if (claimed == 0)
        {
            await RollbackAndClearAsync(scope, cancellationToken);
            return Failure("Permintaan pembayaran ini sudah diproses atau berubah. Muat ulang halaman.", "ConsolidatedRequestAlreadyProcessed");
        }

        var request = await db.ConsolidatedPaymentRequests
            .Include(x => x.Allocations)
            .SingleOrDefaultAsync(x => x.Id == input.RequestId, cancellationToken);
        if (request is null)
        {
            await RollbackAndClearAsync(scope, cancellationToken);
            return Failure("Permintaan pembayaran tidak ditemukan.", "ConsolidatedRequestNotFound");
        }

        // Re-check whether an identical proof hash was confirmed while this request was pending.
        var newlyFlaggedDuplicate = false;
        if (!request.IsDuplicateProofFlagged && !string.IsNullOrWhiteSpace(request.ProofSha256Hash))
        {
            var confirmedDuplicateId = await db.ConsolidatedPaymentRequests.AsNoTracking()
                .Where(x => x.Id != request.Id &&
                            x.Status == ConsolidatedPaymentStatus.Confirmed &&
                            x.ProofSha256Hash == request.ProofSha256Hash)
                .Select(x => (long?)x.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (confirmedDuplicateId.HasValue)
            {
                request.IsDuplicateProofFlagged = true;
                request.DuplicateOfRequestId ??= confirmedDuplicateId;
                newlyFlaggedDuplicate = true;
            }
        }

        if (request.IsDuplicateProofFlagged && !input.AllowDuplicateConfirmation)
        {
            if (newlyFlaggedDuplicate)
            {
                await db.SaveChangesAsync(cancellationToken);
                await scope.CommitAsync(cancellationToken);
            }
            else
            {
                await RollbackAndClearAsync(scope, cancellationToken);
            }
            return Failure(
                "Bukti pembayaran ini terdeteksi mirip/duplikat dengan pembayaran lain. Centang konfirmasi duplikat jika sudah diverifikasi.",
                "DuplicateProofConfirmationRequired");
        }

        var scopedTransactions = await LoadScopedTransactionsQuery(actorUserId, isAdmin)
            .Include(x => x.Participants).ThenInclude(p => p.AccountLink)
            .Include(x => x.Participants).ThenInclude(p => p.PaymentApprovals)
            .Include(x => x.Participants).ThenInclude(p => p.PaymentHistories)
            .Where(tx => tx.Participants.Any(p => p.AccountLink != null && p.AccountLink.UserId == request.MemberUserId))
            .ToListAsync(cancellationToken);

        var candidateParticipants = scopedTransactions
            .Where(tx => string.Equals(NormalizeCurrency(tx.CurrencyCode), request.CurrencyCode, StringComparison.OrdinalIgnoreCase))
            .SelectMany(tx => tx.Participants
                .Where(p => p.AccountLink?.UserId == request.MemberUserId && p.RemainingAmount > 0m)
                .Select(p => (Transaction: tx, Participant: p)))
            .ToList();

        if (!isAdmin && scopedTransactions.Count == 0)
        {
            await RollbackAndClearAsync(scope, cancellationToken);
            return Failure("Anda tidak memiliki akses ke tagihan member ini.", "ConsolidatedRequestNotFound");
        }

        if (candidateParticipants.Count == 0)
        {
            await RollbackAndClearAsync(scope, cancellationToken);
            return Failure("Member ini tidak memiliki sisa tagihan outstanding pada mata uang tersebut.", "NoOutstandingBalanceToAllocate");
        }

        var fifoInputs = ToFifoInputs(candidateParticipants, request.CurrencyCode);
        var plan = calculator.CalculateFifoAllocation(enteredAmount, fifoInputs);

        decimal confirmedAmount;
        decimal excessAmount = 0m;
        string? overpaymentDecision = null;
        if (plan.IsOverpayment)
        {
            if (input.OverpaymentHandling != OverpaymentHandling.CapToOutstanding)
            {
                await RollbackAndClearAsync(scope, cancellationToken);
                return new ConsolidatedPaymentActionResult(
                    false,
                    "Nominal melebihi total tagihan outstanding. Pilih opsi penanganan kelebihan pembayaran atau sesuaikan nominal.",
                    "OverpaymentRequiresDecision",
                    request.Id,
                    plan.ExcessAmount,
                    plan.TotalOutstandingBefore,
                    plan);
            }

            confirmedAmount = plan.TotalOutstandingBefore;
            excessAmount = Math.Round(enteredAmount - confirmedAmount, 2, MidpointRounding.AwayFromZero);
            overpaymentDecision = nameof(OverpaymentHandling.CapToOutstanding);
            plan = calculator.CalculateFifoAllocation(confirmedAmount, fifoInputs);
        }
        else
        {
            confirmedAmount = enteredAmount;
        }

        var now = DateTimeOffset.UtcNow;
        var participantLookup = candidateParticipants.ToDictionary(x => x.Participant.Id);
        ApplyFifoAllocations(
            request,
            plan,
            participantLookup,
            actorUserId,
            PaymentActionType.ConsolidatedTransferConfirmed,
            now);

        request.Status = ConsolidatedPaymentStatus.Confirmed;
        request.RequestedFinalAmount = enteredAmount;
        request.ConfirmedAmount = confirmedAmount;
        request.OverpaymentExcessAmount = excessAmount;
        request.OverpaymentDecision = overpaymentDecision;
        request.WasAmountManuallyAdjusted = request.AiExtractedAmount.HasValue &&
            (enteredAmount != Math.Round(request.AiExtractedAmount.Value, 2, MidpointRounding.AwayFromZero) ||
             confirmedAmount != Math.Round(request.AiExtractedAmount.Value, 2, MidpointRounding.AwayFromZero));
        request.ResolvedByUserId = actorUserId;
        request.ResolvedAt = now;
        request.Note = NormalizeNote(input.Note) ?? request.Note;
        request.ScopedToUploaderUserId = isAdmin ? null : actorUserId;

        db.UserNotifications.Add(new UserNotification
        {
            UserId = request.MemberUserId,
            ConsolidatedPaymentRequest = request,
            Type = NotificationType.ConsolidatedPaymentConfirmed,
            IsRead = false,
            CreatedAt = now
        });

        await db.SaveChangesAsync(cancellationToken);
        await scope.CommitAsync(cancellationToken);

        return new ConsolidatedPaymentActionResult(
            true,
            "Pembayaran berhasil dikonfirmasi dan dialokasikan secara FIFO.",
            "ConsolidatedPaymentConfirmedSuccess",
            request.Id,
            excessAmount,
            plan.RemainingOutstandingAfter,
            plan);
    }

    public async Task<ConsolidatedPaymentActionResult> RejectRequestAsync(
        long requestId,
        int expectedRowVersion,
        string? reason,
        string actorUserId,
        bool isAdmin,
        CancellationToken cancellationToken = default)
    {
        var normalizedReason = NormalizeNote(reason);
        if (normalizedReason is null)
            return Failure("Alasan penolakan wajib diisi.", "RejectReasonRequired");

        await using var scope = await db.Database.BeginTransactionAsync(cancellationToken);
        var claimed = await db.ConsolidatedPaymentRequests
            .Where(x => x.Id == requestId &&
                        x.Status == ConsolidatedPaymentStatus.Pending &&
                        x.RowVersion == expectedRowVersion)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.RowVersion, x => x.RowVersion + 1), cancellationToken);
        if (claimed == 0)
        {
            await RollbackAndClearAsync(scope, cancellationToken);
            return Failure("Permintaan pembayaran ini sudah diproses atau berubah. Muat ulang halaman.", "ConsolidatedRequestAlreadyProcessed");
        }

        var request = await db.ConsolidatedPaymentRequests.SingleOrDefaultAsync(x => x.Id == requestId, cancellationToken);
        if (request is null)
        {
            await RollbackAndClearAsync(scope, cancellationToken);
            return Failure("Permintaan pembayaran tidak ditemukan.", "ConsolidatedRequestNotFound");
        }

        if (!isAdmin)
        {
            var hasScopedBills = await LoadScopedTransactionsQuery(actorUserId, isAdmin: false)
                .AnyAsync(tx => tx.Participants.Any(p => p.AccountLink != null && p.AccountLink.UserId == request.MemberUserId), cancellationToken);
            if (!hasScopedBills)
            {
                await RollbackAndClearAsync(scope, cancellationToken);
                return Failure("Anda tidak memiliki akses ke tagihan member ini.", "ConsolidatedRequestNotFound");
            }
        }

        var now = DateTimeOffset.UtcNow;
        request.Status = ConsolidatedPaymentStatus.Rejected;
        request.RejectionReason = normalizedReason;
        request.ResolvedByUserId = actorUserId;
        request.ResolvedAt = now;
        request.ScopedToUploaderUserId = isAdmin ? null : actorUserId;

        db.UserNotifications.Add(new UserNotification
        {
            UserId = request.MemberUserId,
            ConsolidatedPaymentRequest = request,
            Type = NotificationType.ConsolidatedPaymentRejected,
            IsRead = false,
            CreatedAt = now
        });

        await db.SaveChangesAsync(cancellationToken);
        if (sharePointNotifications is not null)
        {
            var notificationBaseUrl = await LoadScopedTransactionsQuery(actorUserId, isAdmin)
                .Where(tx => tx.Participants.Any(p => p.AccountLink != null && p.AccountLink.UserId == request.MemberUserId) &&
                             !string.IsNullOrWhiteSpace(tx.NotificationBaseUrl))
                .Select(tx => tx.NotificationBaseUrl)
                .FirstOrDefaultAsync(cancellationToken);
            await sharePointNotifications.EnqueueConsolidatedPaymentRejectedAsync(request, actorUserId, notificationBaseUrl, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }
        await scope.CommitAsync(cancellationToken);

        return new ConsolidatedPaymentActionResult(
            true,
            "Permintaan pembayaran ditolak. Saldo tagihan tidak berubah.",
            "ConsolidatedPaymentRejectedSuccess",
            request.Id);
    }

    public async Task<ConsolidatedPaymentActionResult> RecordCashPaymentAsync(
        RecordCashPaymentInput input,
        string actorUserId,
        bool isAdmin,
        CancellationToken cancellationToken = default)
    {
        var enteredAmount = Math.Round(input.Amount, 2, MidpointRounding.AwayFromZero);
        if (enteredAmount <= 0m || enteredAmount > MaxPaymentAmount)
            return Failure("Nominal pembayaran tunai harus lebih dari 0.", "InvalidPaymentAmount");

        var member = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == input.MemberUserId, cancellationToken);
        if (member is null)
            return Failure("Akun member tidak ditemukan.", "MemberNotFound");

        var todayLocal = DateOnly.FromDateTime(DateTimeOffset.Now.LocalDateTime);
        if (input.ReceivedDate.Year < 2000 || input.ReceivedDate > todayLocal.AddDays(1))
            return Failure("Tanggal penerimaan pembayaran tunai tidak valid.", "InvalidCashReceivedDate");

        var normalizedCurrency = NormalizeCurrency(input.CurrencyCode);
        await using var scope = await db.Database.BeginTransactionAsync(cancellationToken);

        var scopedTransactions = await LoadScopedTransactionsQuery(actorUserId, isAdmin)
            .Include(x => x.Participants).ThenInclude(p => p.AccountLink)
            .Include(x => x.Participants).ThenInclude(p => p.PaymentApprovals)
            .Include(x => x.Participants).ThenInclude(p => p.PaymentHistories)
            .Where(tx => tx.Participants.Any(p => p.AccountLink != null && p.AccountLink.UserId == input.MemberUserId))
            .ToListAsync(cancellationToken);

        if (!isAdmin && scopedTransactions.Count == 0)
        {
            await RollbackAndClearAsync(scope, cancellationToken);
            return Failure("Anda tidak memiliki akses ke tagihan member ini.", "MemberNotFound");
        }

        var candidateParticipants = scopedTransactions
            .Where(tx => string.Equals(NormalizeCurrency(tx.CurrencyCode), normalizedCurrency, StringComparison.OrdinalIgnoreCase))
            .SelectMany(tx => tx.Participants
                .Where(p => p.AccountLink?.UserId == input.MemberUserId && p.RemainingAmount > 0m)
                .Select(p => (Transaction: tx, Participant: p)))
            .ToList();

        if (candidateParticipants.Count == 0)
        {
            await RollbackAndClearAsync(scope, cancellationToken);
            return Failure("Member ini tidak memiliki sisa tagihan outstanding pada mata uang tersebut.", "NoOutstandingBalanceToAllocate");
        }

        var fifoInputs = ToFifoInputs(candidateParticipants, normalizedCurrency);
        var plan = calculator.CalculateFifoAllocation(enteredAmount, fifoInputs);

        decimal confirmedAmount;
        decimal excessAmount = 0m;
        string? overpaymentDecision = null;
        if (plan.IsOverpayment)
        {
            if (input.OverpaymentHandling != OverpaymentHandling.CapToOutstanding)
            {
                await RollbackAndClearAsync(scope, cancellationToken);
                return new ConsolidatedPaymentActionResult(
                    false,
                    "Nominal tunai melebihi total tagihan outstanding. Pilih opsi batasi ke sisa tagihan atau ubah nominal.",
                    "OverpaymentRequiresDecision",
                    null,
                    plan.ExcessAmount,
                    plan.TotalOutstandingBefore,
                    plan);
            }

            confirmedAmount = plan.TotalOutstandingBefore;
            excessAmount = Math.Round(enteredAmount - confirmedAmount, 2, MidpointRounding.AwayFromZero);
            overpaymentDecision = nameof(OverpaymentHandling.CapToOutstanding);
            plan = calculator.CalculateFifoAllocation(confirmedAmount, fifoInputs);
        }
        else
        {
            confirmedAmount = enteredAmount;
        }

        var now = DateTimeOffset.UtcNow;
        var request = new ConsolidatedPaymentRequest
        {
            MemberUserId = input.MemberUserId,
            UploadedByUserId = actorUserId,
            PaymentType = ConsolidatedPaymentType.Cash,
            Status = ConsolidatedPaymentStatus.Confirmed,
            CurrencyCode = normalizedCurrency,
            PaymentDate = input.ReceivedDate,
            SubmittedAt = now,
            AiExtractionStatus = AiExtractionStatus.NotApplicable,
            RequestedFinalAmount = enteredAmount,
            ConfirmedAmount = confirmedAmount,
            OverpaymentExcessAmount = excessAmount,
            OverpaymentDecision = overpaymentDecision,
            WasAmountManuallyAdjusted = false,
            ResolvedByUserId = actorUserId,
            ResolvedAt = now,
            Note = NormalizeNote(input.Note),
            ScopedToUploaderUserId = isAdmin ? null : actorUserId
        };
        db.ConsolidatedPaymentRequests.Add(request);

        var participantLookup = candidateParticipants.ToDictionary(x => x.Participant.Id);
        ApplyFifoAllocations(
            request,
            plan,
            participantLookup,
            actorUserId,
            PaymentActionType.CashPaymentRecorded,
            now);

        db.UserNotifications.Add(new UserNotification
        {
            UserId = input.MemberUserId,
            ConsolidatedPaymentRequest = request,
            Type = NotificationType.CashPaymentRecorded,
            IsRead = false,
            CreatedAt = now
        });

        await db.SaveChangesAsync(cancellationToken);
        await scope.CommitAsync(cancellationToken);

        return new ConsolidatedPaymentActionResult(
            true,
            "Pembayaran tunai berhasil dicatat dan dialokasikan secara FIFO.",
            "CashPaymentRecordedSuccess",
            request.Id,
            excessAmount,
            plan.RemainingOutstandingAfter,
            plan);
    }

    public async Task<IReadOnlyList<ConsolidatedPaymentHistoryItem>> GetMemberConsolidatedRequestsAsync(
        string memberUserId,
        CancellationToken cancellationToken = default)
    {
        var requests = (await db.ConsolidatedPaymentRequests.AsNoTracking()
                .Where(x => x.MemberUserId == memberUserId)
                .Include(x => x.ResolvedByUser)
                .Include(x => x.Allocations).ThenInclude(a => a.Transaction)
                .ToListAsync(cancellationToken))
            .OrderByDescending(x => x.ResolvedAt ?? x.SubmittedAt)
            .ThenByDescending(x => x.Id)
            .ToList();

        return requests.Select(req => ToHistoryItem(req, scopedUploaderUserId: null)).ToList();
    }

    public async Task<ConsolidatedPaymentRequest?> GetAuthorizedProofRequestAsync(
        long requestId,
        string currentUserId,
        bool isAdmin,
        bool memberSelfOnly,
        CancellationToken cancellationToken = default)
    {
        var request = await db.ConsolidatedPaymentRequests.AsNoTracking()
            .Include(x => x.Allocations).ThenInclude(a => a.Transaction)
            .SingleOrDefaultAsync(x => x.Id == requestId, cancellationToken);
        if (request is null || string.IsNullOrWhiteSpace(request.ProofFileName))
            return null;

        if (memberSelfOnly)
            return string.Equals(request.MemberUserId, currentUserId, StringComparison.Ordinal) ? request : null;

        if (isAdmin)
            return request;

        if (string.Equals(request.ScopedToUploaderUserId, currentUserId, StringComparison.Ordinal) ||
            request.Allocations.Any(a => a.Transaction?.UploadedByUserId == currentUserId))
            return request;

        if (request.Status == ConsolidatedPaymentStatus.Pending)
        {
            var scopedTxs = await LoadScopedTransactionsQuery(currentUserId, isAdmin: false)
                .AsNoTracking()
                .Where(tx => tx.Participants.Any(p => p.AccountLink != null && p.AccountLink.UserId == request.MemberUserId))
                .ToListAsync(cancellationToken);
            var hasScopedOutstanding = scopedTxs.Any(tx =>
                string.Equals(NormalizeCurrency(tx.CurrencyCode), request.CurrencyCode, StringComparison.OrdinalIgnoreCase) &&
                tx.Participants.Any(p => p.AccountLink?.UserId == request.MemberUserId && p.RemainingAmount > 0m));
            if (hasScopedOutstanding) return request;
        }

        return null;
    }

    private void ApplyFifoAllocations(
        ConsolidatedPaymentRequest request,
        FifoAllocationPlan plan,
        IReadOnlyDictionary<long, (BillTransaction Transaction, TransactionParticipant Participant)> participantLookup,
        string actorUserId,
        PaymentActionType actionType,
        DateTimeOffset now)
    {
        var order = 0;
        var touchedTransactions = new HashSet<BillTransaction>();
        foreach (var item in plan.Items.Where(x => x.AllocatedAmount > 0m))
        {
            order++;
            var (tx, participant) = participantLookup[item.ParticipantId];
            touchedTransactions.Add(tx);

            request.Allocations.Add(new ConsolidatedPaymentAllocation
            {
                ConsolidatedPaymentRequest = request,
                ParticipantId = participant.Id,
                TransactionId = tx.Id,
                AllocationOrder = order,
                AllocatedAmount = item.AllocatedAmount,
                ParticipantAmountBefore = item.OriginalAmount,
                PaidAmountBefore = item.PaidBefore,
                PaidAmountAfter = item.PaidAfter,
                RemainingAmountAfter = item.RemainingAfter,
                StatusBefore = item.StatusBefore,
                StatusAfter = item.StatusAfter,
                CreatedAt = now
            });

            participant.PaidAmount = item.PaidAfter;
            participant.PaymentStatus = item.StatusAfter;
            if (item.StatusAfter == ParticipantPaymentStatus.Paid)
            {
                participant.PaidAt = now;
                participant.MarkedPaidByUserId = actorUserId;
            }
            else
            {
                participant.PaidAt = null;
                participant.MarkedPaidByUserId = null;
            }

            // Close any pending single-transaction payment approvals on settled/partially-settled participants
            // so a legacy claim cannot later override or double-confirm this FIFO allocation.
            foreach (var pendingApproval in participant.PaymentApprovals.Where(a => a.Status == PaymentApprovalStatus.Pending))
            {
                pendingApproval.Status = item.StatusAfter == ParticipantPaymentStatus.Paid
                    ? PaymentApprovalStatus.Approved
                    : PaymentApprovalStatus.Rejected;
                pendingApproval.ResolvedByUserId = actorUserId;
                pendingApproval.ResolvedAt = now;
                pendingApproval.Note = item.StatusAfter == ParticipantPaymentStatus.Paid
                    ? "Settled via consolidated payment"
                    : "Superseded by partial consolidated payment";
            }

            participant.PaymentHistories.Add(new PaymentHistory
            {
                PreviousStatus = item.StatusBefore,
                NewStatus = item.StatusAfter,
                ChangedByUserId = actorUserId,
                ChangedAt = now,
                ActionType = actionType,
                Note = BuildAllocationHistoryNote(item.AllocatedAmount, item.RemainingAfter, request.Note)
            });
        }

        foreach (var tx in touchedTransactions)
        {
            tx.Status = TransactionStatusService.Calculate(tx.Participants.Select(p => p.PaymentStatus));
            tx.UpdatedAt = now;
        }
    }

    private static string BuildAllocationHistoryNote(decimal allocatedAmount, decimal remainingAfter, string? requestNote)
    {
        var summary = $"FIFO allocated {allocatedAmount:0.##}, remaining {remainingAfter:0.##}";
        if (string.IsNullOrWhiteSpace(requestNote)) return summary;
        var combined = $"{summary} · {requestNote}";
        return combined.Length <= 500 ? combined : combined[..500];
    }

    private IQueryable<BillTransaction> LoadScopedTransactionsQuery(string currentUserId, bool isAdmin)
    {
        var query = db.Transactions
            .Where(x => x.Status != TransactionStatus.Draft)
            .Include(x => x.UploadedByUser)
            .Include(x => x.Participants).ThenInclude(p => p.AccountLink);
        return isAdmin ? query : query.Where(x => x.UploadedByUserId == currentUserId);
    }

    private async Task<List<(BillTransaction Transaction, TransactionParticipant Participant)>> LoadScopedMemberEntriesAsync(
        string memberUserId,
        string currentUserId,
        bool isAdmin,
        CancellationToken cancellationToken)
    {
        var transactions = await LoadScopedTransactionsQuery(currentUserId, isAdmin)
            .AsNoTracking()
            .Where(tx => tx.Participants.Any(p => p.AccountLink != null && p.AccountLink.UserId == memberUserId))
            .ToListAsync(cancellationToken);

        return transactions
            .SelectMany(tx => tx.Participants
                .Where(p => p.AccountLink?.UserId == memberUserId)
                .Select(p => (Transaction: tx, Participant: p)))
            .ToList();
    }

    private async Task<List<string>> ResolveApproverRecipientIdsAsync(
        IEnumerable<string> uploaderUserIds,
        string excludeUserId,
        CancellationToken cancellationToken)
    {
        var adminUserIds = await db.UserRoles
            .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => new { ur.UserId, r.Name })
            .Where(x => x.Name == DatabaseSeeder.AdminRole)
            .Select(x => x.UserId)
            .ToListAsync(cancellationToken);

        var candidateIds = adminUserIds
            .Concat(uploaderUserIds)
            .Where(id => !string.IsNullOrWhiteSpace(id) && !string.Equals(id, excludeUserId, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (candidateIds.Count == 0) return [];

        var now = DateTimeOffset.UtcNow;
        var users = await db.Users.AsNoTracking()
            .Where(x => candidateIds.Contains(x.Id))
            .ToListAsync(cancellationToken);

        return users
            .Where(x => x.LockoutEnd is null || x.LockoutEnd < now)
            .Select(x => x.Id)
            .ToList();
    }

    private static List<FifoBillInput> ToFifoInputs(
        IEnumerable<(BillTransaction Transaction, TransactionParticipant Participant)> entries,
        string currencyCode)
    {
        var normalizedCurrency = NormalizeCurrency(currencyCode);
        return entries
            .Where(x => x.Participant.RemainingAmount > 0m &&
                        string.Equals(NormalizeCurrency(x.Transaction.CurrencyCode), normalizedCurrency, StringComparison.OrdinalIgnoreCase))
            .Select(x => new FifoBillInput(
                x.Participant.Id,
                x.Transaction.Id,
                x.Transaction.TransactionNumber,
                x.Transaction.MerchantName,
                EffectiveDate(x.Transaction),
                x.Transaction.CreatedAt,
                x.Participant.Amount,
                x.Participant.EffectivePaidAmount,
                x.Participant.PaymentStatus))
            .ToList();
    }

    private static PendingConsolidatedRequestItem ToPendingItem(
        ConsolidatedPaymentRequest req,
        decimal memberOutstanding,
        FifoAllocationPlan? preview) => new(
            req.Id,
            req.MemberUserId,
            req.MemberUser is not null ? DisplayNameFor(req.MemberUser) : req.MemberUserId,
            req.MemberUser?.UserName ?? string.Empty,
            NormalizeCurrency(req.CurrencyCode),
            req.SubmittedAt,
            req.PaymentDate,
            !string.IsNullOrWhiteSpace(req.ProofFileName),
            req.ProofOriginalFileName,
            req.AiExtractionStatus,
            req.AiExtractedAmount,
            req.AiExtractedCurrency,
            req.AiConfidence,
            req.AiNeedsReview,
            req.AiReferenceNumber,
            ParseWarnings(req.AiWarningsJson),
            req.AiErrorMessage,
            req.IsDuplicateProofFlagged,
            req.DuplicateOfRequestId,
            req.Note,
            req.RowVersion,
            memberOutstanding,
            preview);

    private static ConsolidatedPaymentHistoryItem ToHistoryItem(
        ConsolidatedPaymentRequest req,
        string? scopedUploaderUserId)
    {
        var allocations = req.Allocations
            .Where(a => scopedUploaderUserId is null || a.Transaction?.UploadedByUserId == scopedUploaderUserId)
            .OrderBy(a => a.AllocationOrder)
            .ThenBy(a => a.Id)
            .Select(a => new ConsolidatedAllocationDetailItem(
                a.ParticipantId,
                a.TransactionId,
                a.Transaction?.TransactionNumber ?? $"#{a.TransactionId}",
                a.Transaction?.MerchantName ?? "-",
                a.Transaction is not null ? EffectiveDate(a.Transaction) : req.PaymentDate,
                a.AllocationOrder,
                a.AllocatedAmount,
                a.RemainingAmountAfter,
                a.StatusBefore,
                a.StatusAfter))
            .ToList();

        return new ConsolidatedPaymentHistoryItem(
            req.Id,
            req.PaymentType,
            req.Status,
            NormalizeCurrency(req.CurrencyCode),
            req.PaymentDate,
            req.SubmittedAt,
            req.ResolvedAt,
            req.AiExtractedAmount,
            req.RequestedFinalAmount,
            req.ConfirmedAmount,
            req.OverpaymentExcessAmount,
            req.OverpaymentDecision,
            req.WasAmountManuallyAdjusted,
            req.AiExtractionStatus,
            req.AiConfidence,
            req.IsDuplicateProofFlagged,
            req.ResolvedByUser is not null ? DisplayNameFor(req.ResolvedByUser) : null,
            !string.IsNullOrWhiteSpace(req.ProofFileName),
            req.ProofOriginalFileName,
            req.Note,
            req.RejectionReason,
            allocations);
    }

    private static IReadOnlyList<string> ParseWarnings(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static DateOnly EffectiveDate(BillTransaction tx) =>
        tx.TransactionDate ?? DateOnly.FromDateTime(tx.UploadDate.LocalDateTime);

    private static string NormalizeCurrency(string? currencyCode) =>
        string.IsNullOrWhiteSpace(currencyCode) ? "IDR" : currencyCode.Trim().ToUpperInvariant();

    private static decimal ToReporting(BillTransaction tx, decimal amount) =>
        Math.Round(amount * (tx.ExchangeRateToReporting <= 0m ? 1m : tx.ExchangeRateToReporting), 2, MidpointRounding.AwayFromZero);

    private static string DisplayNameFor(ApplicationUser user) =>
        string.IsNullOrWhiteSpace(user.DisplayName) ? (user.UserName ?? user.Id) : user.DisplayName;

    private static string? NormalizeNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        var trimmed = note.Trim();
        return trimmed.Length <= 500 ? trimmed : trimmed[..500];
    }

    private static string? TrimBounded(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private async Task RollbackAndClearAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction scope,
        CancellationToken cancellationToken)
    {
        await scope.RollbackAsync(cancellationToken);
        db.ChangeTracker.Clear();
    }

    private static ConsolidatedPaymentActionResult Failure(string message, string? messageKey = null) =>
        new(false, message, messageKey);
}
