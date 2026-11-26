using System.Text.Json;
using ImageMagick;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Splitbill.Data;
using Splitbill.Models;
using Splitbill.Services;

namespace Splitbill.Tests;

public sealed class MemberBalanceFifoTests : IDisposable
{
    private readonly SqliteConnection connection = new("Data Source=:memory:;Foreign Keys=True");
    private readonly ApplicationDbContext db;
    private readonly string tempRoot = Path.Combine(Path.GetTempPath(), "Splitbill-mb-tests-" + Guid.NewGuid().ToString("N"));
    private readonly PaymentProofStorageService proofStorage;
    private readonly SplitBillCalculator calculator = new();

    public MemberBalanceFifoTests()
    {
        connection.Open();
        db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        db.Database.EnsureCreated();
        Directory.CreateDirectory(tempRoot);
        proofStorage = new PaymentProofStorageService(new TestEnvironment { ContentRootPath = tempRoot });

        db.Users.AddRange(
            new ApplicationUser { Id = "admin", UserName = "admin", DisplayName = "Admin User" },
            new ApplicationUser { Id = "mod1", UserName = "mod1", DisplayName = "Moderator One" },
            new ApplicationUser { Id = "mod2", UserName = "mod2", DisplayName = "Moderator Two" },
            new ApplicationUser { Id = "member1", UserName = "member1", DisplayName = "Budi Santoso" },
            new ApplicationUser { Id = "member2", UserName = "member2", DisplayName = "Siti Aminah" });
        db.SaveChanges();
        db.ChangeTracker.Clear();
    }

    [Fact]
    public void CalculateFifoAllocation_OrdersOldestToNewestEvenWhenInputUnsorted()
    {
        var newest = new FifoBillInput(3, 30, "TRX-03", "Store C", new DateOnly(2026, 10, 15),
            new DateTimeOffset(2026, 10, 15, 10, 0, 0, TimeSpan.Zero), 20_000m, 0m, ParticipantPaymentStatus.Unpaid);
        var oldestTie2 = new FifoBillInput(2, 20, "TRX-02", "Store B", new DateOnly(2026, 10, 1),
            new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero), 15_000m, 0m, ParticipantPaymentStatus.Unpaid);
        var oldestTie1 = new FifoBillInput(1, 10, "TRX-01", "Store A", new DateOnly(2026, 10, 1),
            new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero), 30_000m, 0m, ParticipantPaymentStatus.Unpaid);

        var plan = calculator.CalculateFifoAllocation(35_000m, [newest, oldestTie2, oldestTie1]);

        Assert.Equal(3, plan.Items.Count);
        Assert.Equal("TRX-01", plan.Items[0].TransactionNumber);
        Assert.Equal(30_000m, plan.Items[0].AllocatedAmount);
        Assert.Equal(ParticipantPaymentStatus.Paid, plan.Items[0].StatusAfter);

        Assert.Equal("TRX-02", plan.Items[1].TransactionNumber);
        Assert.Equal(5_000m, plan.Items[1].AllocatedAmount);
        Assert.Equal(10_000m, plan.Items[1].RemainingAfter);
        Assert.Equal(ParticipantPaymentStatus.Partial, plan.Items[1].StatusAfter);

        Assert.Equal("TRX-03", plan.Items[2].TransactionNumber);
        Assert.Equal(0m, plan.Items[2].AllocatedAmount);
        Assert.Equal(ParticipantPaymentStatus.Unpaid, plan.Items[2].StatusAfter);
    }

    [Fact]
    public void CalculateFifoAllocation_PromptMultiBillExample_MatchesExactSpec()
    {
        var bills = new[]
        {
            new FifoBillInput(1, 1, "TRX-A", "Warung A", new DateOnly(2026, 10, 1), DateTimeOffset.UtcNow.AddDays(-10), 30_000m, 0m, ParticipantPaymentStatus.Unpaid),
            new FifoBillInput(2, 2, "TRX-B", "Warung B", new DateOnly(2026, 10, 2), DateTimeOffset.UtcNow.AddDays(-9), 15_000m, 0m, ParticipantPaymentStatus.Unpaid),
            new FifoBillInput(3, 3, "TRX-C", "Warung C", new DateOnly(2026, 10, 3), DateTimeOffset.UtcNow.AddDays(-8), 50_000m, 0m, ParticipantPaymentStatus.Unpaid)
        };

        var plan = calculator.CalculateFifoAllocation(45_000m, bills);

        Assert.False(plan.IsOverpayment);
        Assert.Equal(95_000m, plan.TotalOutstandingBefore);
        Assert.Equal(45_000m, plan.TotalAllocated);
        Assert.Equal(50_000m, plan.RemainingOutstandingAfter);

        Assert.Equal(ParticipantPaymentStatus.Paid, plan.Items[0].StatusAfter);
        Assert.Equal(30_000m, plan.Items[0].AllocatedAmount);
        Assert.Equal(0m, plan.Items[0].RemainingAfter);

        Assert.Equal(ParticipantPaymentStatus.Paid, plan.Items[1].StatusAfter);
        Assert.Equal(15_000m, plan.Items[1].AllocatedAmount);
        Assert.Equal(0m, plan.Items[1].RemainingAfter);

        Assert.Equal(ParticipantPaymentStatus.Unpaid, plan.Items[2].StatusAfter);
        Assert.Equal(0m, plan.Items[2].AllocatedAmount);
        Assert.Equal(50_000m, plan.Items[2].RemainingAfter);
    }

    [Fact]
    public void CalculateFifoAllocation_UnderpaymentLeavesNewestAffectedPartialAndSupportsSubsequentSettlement()
    {
        var bills = new[]
        {
            new FifoBillInput(1, 1, "TRX-1", "Merchant 1", new DateOnly(2026, 10, 1), DateTimeOffset.UtcNow.AddDays(-3), 60_000m, 0m, ParticipantPaymentStatus.Unpaid),
            new FifoBillInput(2, 2, "TRX-2", "Merchant 2", new DateOnly(2026, 10, 2), DateTimeOffset.UtcNow.AddDays(-2), 40_000m, 0m, ParticipantPaymentStatus.Unpaid),
            new FifoBillInput(3, 3, "TRX-3", "Merchant 3", new DateOnly(2026, 10, 3), DateTimeOffset.UtcNow.AddDays(-1), 50_000m, 0m, ParticipantPaymentStatus.Unpaid)
        };

        var firstPlan = calculator.CalculateFifoAllocation(145_000m, bills);

        Assert.False(firstPlan.IsOverpayment);
        Assert.Equal(150_000m, firstPlan.TotalOutstandingBefore);
        Assert.Equal(145_000m, firstPlan.TotalAllocated);
        Assert.Equal(5_000m, firstPlan.RemainingOutstandingAfter);
        Assert.Equal(ParticipantPaymentStatus.Paid, firstPlan.Items[0].StatusAfter);
        Assert.Equal(ParticipantPaymentStatus.Paid, firstPlan.Items[1].StatusAfter);
        Assert.Equal(ParticipantPaymentStatus.Partial, firstPlan.Items[2].StatusAfter);
        Assert.Equal(45_000m, firstPlan.Items[2].AllocatedAmount);
        Assert.Equal(5_000m, firstPlan.Items[2].RemainingAfter);

        var remainingBill = new FifoBillInput(3, 3, "TRX-3", "Merchant 3", new DateOnly(2026, 10, 3), DateTimeOffset.UtcNow.AddDays(-1), 50_000m, 45_000m, ParticipantPaymentStatus.Partial);
        var secondPlan = calculator.CalculateFifoAllocation(5_000m, [remainingBill]);
        Assert.Equal(ParticipantPaymentStatus.Paid, secondPlan.Items[0].StatusAfter);
        Assert.Equal(0m, secondPlan.RemainingOutstandingAfter);
    }

    [Fact]
    public void CalculateFifoAllocation_PreservesDecimalPrecisionAndMidpointRounding()
    {
        var bills = new[]
        {
            new FifoBillInput(1, 1, "TRX-D1", "Cafe 1", new DateOnly(2026, 10, 1), DateTimeOffset.UtcNow.AddDays(-2), 100.25m, 0m, ParticipantPaymentStatus.Unpaid),
            new FifoBillInput(2, 2, "TRX-D2", "Cafe 2", new DateOnly(2026, 10, 2), DateTimeOffset.UtcNow.AddDays(-1), 50.75m, 0m, ParticipantPaymentStatus.Unpaid)
        };

        var plan = calculator.CalculateFifoAllocation(120.50m, bills);

        Assert.Equal(151.00m, plan.TotalOutstandingBefore);
        Assert.Equal(120.50m, plan.TotalAllocated);
        Assert.Equal(30.50m, plan.RemainingOutstandingAfter);
        Assert.Equal(100.25m, plan.Items[0].AllocatedAmount);
        Assert.Equal(ParticipantPaymentStatus.Paid, plan.Items[0].StatusAfter);
        Assert.Equal(20.25m, plan.Items[1].AllocatedAmount);
        Assert.Equal(30.50m, plan.Items[1].RemainingAfter);
        Assert.Equal(ParticipantPaymentStatus.Partial, plan.Items[1].StatusAfter);

        var midpointPlan = calculator.CalculateFifoAllocation(100.255m, [bills[0]]);
        Assert.True(midpointPlan.IsOverpayment);
        Assert.Equal(100.26m, midpointPlan.PaymentAmount);
        Assert.Equal(0.01m, midpointPlan.ExcessAmount);
    }

    [Fact]
    public void CalculateFifoAllocation_DetectsOverpaymentAndExcessAmount()
    {
        var bills = new[]
        {
            new FifoBillInput(1, 1, "TRX-O1", "Merchant", new DateOnly(2026, 10, 1), DateTimeOffset.UtcNow, 75_000m, 0m, ParticipantPaymentStatus.Unpaid)
        };

        var plan = calculator.CalculateFifoAllocation(100_000m, bills);

        Assert.True(plan.IsOverpayment);
        Assert.Equal(75_000m, plan.TotalOutstandingBefore);
        Assert.Equal(75_000m, plan.TotalAllocated);
        Assert.Equal(0m, plan.RemainingOutstandingAfter);
        Assert.Equal(25_000m, plan.ExcessAmount);
    }

    [Theory]
    [InlineData(AiApiMode.Responses)]
    [InlineData(AiApiMode.ChatCompletions)]
    public void AiResponseParser_ParsePaymentProof_ReadsBothProviderEnvelopes(AiApiMode mode)
    {
        const string payload = """
            {"schemaVersion":"1.0","amount":145000,"currency":"IDR","transferDate":"2026-11-20","referenceNumber":"REF-99182","senderName":"Budi","recipientName":"Admin","confidence":0.93,"needsReview":false,"warnings":[]}
            """;

        var envelope = mode == AiApiMode.Responses
            ? JsonSerializer.Serialize(new { output = new[] { new { content = new[] { new { type = "output_text", text = payload } } } } })
            : JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = payload } } } });

        var parsed = AiResponseParser.ParsePaymentProof(envelope, mode);

        Assert.Equal(145_000m, parsed.Amount);
        Assert.Equal("IDR", parsed.Currency);
        Assert.Equal("REF-99182", parsed.ReferenceNumber);
        Assert.Equal(0.93m, parsed.Confidence);
        Assert.False(parsed.NeedsReview);
    }

    [Fact]
    public void AiResponseParser_ParsePaymentProof_HandlesUnreadableAndLowConfidencePayloads()
    {
        const string unreadable = """
            {"schemaVersion":"1.0","amount":null,"currency":"idr","transferDate":null,"referenceNumber":null,"senderName":null,"recipientName":null,"confidence":0.22,"needsReview":true,"warnings":["Blurry transfer amount"]}
            """;
        var envelope = JsonSerializer.Serialize(new { output_text = $"```json\n{unreadable}\n```" });

        var parsed = AiResponseParser.ParsePaymentProof(envelope, AiApiMode.Responses);

        Assert.Null(parsed.Amount);
        Assert.Equal("IDR", parsed.Currency);
        Assert.Equal(0.22m, parsed.Confidence);
        Assert.True(parsed.NeedsReview);
        Assert.Single(parsed.Warnings, "Blurry transfer amount");
    }

    [Fact]
    public async Task ExactMultiBillConsolidatedConfirmation_AllocatesFifoSettlesBillsAndNotifies()
    {
        var p1 = await SeedTransactionAsync("TRX-E1", "Warung Pagi", "mod1", "member1", 30_000m, new DateOnly(2026, 10, 1));
        var p2 = await SeedTransactionAsync("TRX-E2", "Kopi Siang", "admin", "member1", 15_000m, new DateOnly(2026, 10, 2));
        var p3 = await SeedTransactionAsync("TRX-E3", "Makan Malam", "mod1", "member1", 50_000m, new DateOnly(2026, 10, 3));

        var ai = new StubAiPaymentProofService(new PaymentProofAiResult
        {
            Amount = 45_000m,
            Currency = "IDR",
            ReferenceNumber = "TRF-2026-01",
            Confidence = 0.94m,
            NeedsReview = false
        });

        var service = CreateService(ai);
        var proof = await StoreImageAsync(10, 20, 30);
        var submit = await service.SubmitConsolidatedProofAsync("member1", proof);
        Assert.True(submit.Succeeded);
        Assert.NotNull(submit.RequestId);

        var request = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == submit.RequestId!.Value);
        Assert.Equal(AiExtractionStatus.Succeeded, request.AiExtractionStatus);
        Assert.Equal(45_000m, request.AiExtractedAmount);
        Assert.Equal(ConsolidatedPaymentStatus.Pending, request.Status);
        Assert.True(await db.UserNotifications.AnyAsync(x =>
            x.ConsolidatedPaymentRequestId == request.Id &&
            x.Type == NotificationType.ConsolidatedPaymentSubmitted));

        var confirm = await service.ConfirmRequestAsync(
            new ConfirmConsolidatedRequestInput(request.Id, request.RowVersion, 45_000m),
            actorUserId: "admin",
            isAdmin: true);

        Assert.True(confirm.Succeeded);
        db.ChangeTracker.Clear();

        var reloadedReq = await db.ConsolidatedPaymentRequests
            .Include(x => x.Allocations)
            .SingleAsync(x => x.Id == request.Id);
        Assert.Equal(ConsolidatedPaymentStatus.Confirmed, reloadedReq.Status);
        Assert.Equal(45_000m, reloadedReq.ConfirmedAmount);
        Assert.Equal("admin", reloadedReq.ResolvedByUserId);
        Assert.NotNull(reloadedReq.ResolvedAt);
        Assert.False(reloadedReq.WasAmountManuallyAdjusted);
        Assert.Equal(proof.FileName, reloadedReq.ProofFileName);
        Assert.Equal(2, reloadedReq.Allocations.Count);

        var dbP1 = await db.TransactionParticipants.Include(x => x.Transaction).Include(x => x.PaymentHistories).SingleAsync(x => x.Id == p1.ParticipantId);
        var dbP2 = await db.TransactionParticipants.Include(x => x.Transaction).Include(x => x.PaymentHistories).SingleAsync(x => x.Id == p2.ParticipantId);
        var dbP3 = await db.TransactionParticipants.Include(x => x.Transaction).SingleAsync(x => x.Id == p3.ParticipantId);

        Assert.Equal(ParticipantPaymentStatus.Paid, dbP1.PaymentStatus);
        Assert.Equal(30_000m, dbP1.PaidAmount);
        Assert.Equal(0m, dbP1.RemainingAmount);
        Assert.Equal(TransactionStatus.Paid, dbP1.Transaction!.Status);
        Assert.Contains(dbP1.PaymentHistories, x => x.ActionType == PaymentActionType.ConsolidatedTransferConfirmed);

        Assert.Equal(ParticipantPaymentStatus.Paid, dbP2.PaymentStatus);
        Assert.Equal(15_000m, dbP2.PaidAmount);
        Assert.Equal(0m, dbP2.RemainingAmount);
        Assert.Equal(TransactionStatus.Paid, dbP2.Transaction!.Status);
        Assert.Contains(dbP2.PaymentHistories, x => x.ActionType == PaymentActionType.ConsolidatedTransferConfirmed);

        Assert.Equal(ParticipantPaymentStatus.Unpaid, dbP3.PaymentStatus);
        Assert.Equal(0m, dbP3.PaidAmount);
        Assert.Equal(50_000m, dbP3.RemainingAmount);
        Assert.Equal(TransactionStatus.Unpaid, dbP3.Transaction!.Status);

        Assert.True(await db.UserNotifications.AnyAsync(x =>
            x.UserId == "member1" &&
            x.ConsolidatedPaymentRequestId == request.Id &&
            x.Type == NotificationType.ConsolidatedPaymentConfirmed));
    }

    [Fact]
    public async Task UnderpaymentConfirmation_LeavesNewestAffectedBillPartialWithoutSyntheticPendingRequest()
    {
        var p1 = await SeedTransactionAsync("TRX-U1", "Toko 1", "admin", "member1", 60_000m, new DateOnly(2026, 10, 1));
        var p2 = await SeedTransactionAsync("TRX-U2", "Toko 2", "admin", "member1", 40_000m, new DateOnly(2026, 10, 2));
        var p3 = await SeedTransactionAsync("TRX-U3", "Toko 3", "admin", "member1", 50_000m, new DateOnly(2026, 10, 3));

        var service = CreateService(new StubAiPaymentProofService(new PaymentProofAiResult
        {
            Amount = 145_000m,
            Currency = "IDR",
            ReferenceNumber = "TRF-UNDER-1",
            Confidence = 0.90m
        }));

        var submit1 = await service.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(1, 2, 3));
        var req1 = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == submit1.RequestId!.Value);

        var confirm1 = await service.ConfirmRequestAsync(new ConfirmConsolidatedRequestInput(req1.Id, req1.RowVersion, 145_000m), "admin", true);
        Assert.True(confirm1.Succeeded);
        Assert.Equal(5_000m, confirm1.AvailableOutstanding);
        db.ChangeTracker.Clear();

        var dbP1 = await db.TransactionParticipants.Include(x => x.Transaction).SingleAsync(x => x.Id == p1.ParticipantId);
        var dbP2 = await db.TransactionParticipants.Include(x => x.Transaction).SingleAsync(x => x.Id == p2.ParticipantId);
        var dbP3 = await db.TransactionParticipants.Include(x => x.Transaction).SingleAsync(x => x.Id == p3.ParticipantId);

        Assert.Equal(ParticipantPaymentStatus.Paid, dbP1.PaymentStatus);
        Assert.Equal(ParticipantPaymentStatus.Paid, dbP2.PaymentStatus);
        Assert.Equal(ParticipantPaymentStatus.Partial, dbP3.PaymentStatus);
        Assert.Equal(45_000m, dbP3.PaidAmount);
        Assert.Equal(5_000m, dbP3.RemainingAmount);
        Assert.Equal(TransactionStatus.Partial, dbP3.Transaction!.Status);

        // No artificial second approval request may be created automatically.
        Assert.Equal(0, await db.ConsolidatedPaymentRequests.CountAsync(x => x.Status == ConsolidatedPaymentStatus.Pending));
        Assert.Equal(1, await db.ConsolidatedPaymentRequests.CountAsync());

        // Member later uploads another proof for the remaining Rp5.000.
        var service2 = CreateService(new StubAiPaymentProofService(new PaymentProofAiResult
        {
            Amount = 5_000m,
            Currency = "IDR",
            ReferenceNumber = "TRF-UNDER-2",
            Confidence = 0.95m
        }));
        var submit2 = await service2.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(40, 50, 60));
        var req2 = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == submit2.RequestId!.Value);
        var confirm2 = await service2.ConfirmRequestAsync(new ConfirmConsolidatedRequestInput(req2.Id, req2.RowVersion, 5_000m), "admin", true);
        Assert.True(confirm2.Succeeded);
        Assert.Equal(0m, confirm2.AvailableOutstanding);

        db.ChangeTracker.Clear();
        dbP3 = await db.TransactionParticipants.Include(x => x.Transaction).SingleAsync(x => x.Id == p3.ParticipantId);
        Assert.Equal(ParticipantPaymentStatus.Paid, dbP3.PaymentStatus);
        Assert.Equal(50_000m, dbP3.PaidAmount);
        Assert.Equal(0m, dbP3.RemainingAmount);
        Assert.Equal(TransactionStatus.Paid, dbP3.Transaction!.Status);
    }

    [Fact]
    public async Task CashPayment_AllocatesUsingExactSameFifoRulesAndCreatesAuditTrail()
    {
        var p1 = await SeedTransactionAsync("TRX-C1", "Bakmi", "admin", "member1", 25_000m, new DateOnly(2026, 10, 1));
        var p2 = await SeedTransactionAsync("TRX-C2", "Es Teh", "admin", "member1", 35_000m, new DateOnly(2026, 10, 5));

        var service = CreateService();
        var receivedDate = DateOnly.FromDateTime(DateTime.Today);
        var result = await service.RecordCashPaymentAsync(
            new RecordCashPaymentInput("member1", 40_000m, receivedDate, "IDR", OverpaymentHandling.None, "Tunai di meja pantry"),
            actorUserId: "admin",
            isAdmin: true);

        Assert.True(result.Succeeded);
        db.ChangeTracker.Clear();

        var cashRequest = await db.ConsolidatedPaymentRequests
            .Include(x => x.Allocations)
            .SingleAsync(x => x.Id == result.RequestId!.Value);
        Assert.Equal(ConsolidatedPaymentType.Cash, cashRequest.PaymentType);
        Assert.Equal(ConsolidatedPaymentStatus.Confirmed, cashRequest.Status);
        Assert.Equal(receivedDate, cashRequest.PaymentDate);
        Assert.Equal(40_000m, cashRequest.ConfirmedAmount);
        Assert.Equal("admin", cashRequest.ResolvedByUserId);
        Assert.Equal("Tunai di meja pantry", cashRequest.Note);
        Assert.Equal(2, cashRequest.Allocations.Count);

        var dbP1 = await db.TransactionParticipants.Include(x => x.PaymentHistories).SingleAsync(x => x.Id == p1.ParticipantId);
        var dbP2 = await db.TransactionParticipants.Include(x => x.PaymentHistories).SingleAsync(x => x.Id == p2.ParticipantId);
        Assert.Equal(ParticipantPaymentStatus.Paid, dbP1.PaymentStatus);
        Assert.Equal(ParticipantPaymentStatus.Partial, dbP2.PaymentStatus);
        Assert.Equal(15_000m, dbP2.PaidAmount);
        Assert.Equal(20_000m, dbP2.RemainingAmount);
        Assert.Contains(dbP1.PaymentHistories, x => x.ActionType == PaymentActionType.CashPaymentRecorded);
        Assert.True(await db.UserNotifications.AnyAsync(x =>
            x.UserId == "member1" &&
            x.ConsolidatedPaymentRequestId == cashRequest.Id &&
            x.Type == NotificationType.CashPaymentRecorded));
    }

    [Fact]
    public async Task RejectRequest_RequiresReasonPreservesBalancesAndCreatesNotification()
    {
        var p1 = await SeedTransactionAsync("TRX-R1", "Bakery", "admin", "member1", 50_000m, new DateOnly(2026, 10, 1));
        var service = CreateService();
        var submit = await service.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(77, 88, 99));
        var req = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == submit.RequestId!.Value);

        var missingReason = await service.RejectRequestAsync(req.Id, req.RowVersion, "   ", "admin", true);
        Assert.False(missingReason.Succeeded);
        Assert.Equal("RejectReasonRequired", missingReason.MessageKey);

        var rejected = await service.RejectRequestAsync(req.Id, req.RowVersion, "Mutasi rekening belum masuk", "admin", true);
        Assert.True(rejected.Succeeded);
        db.ChangeTracker.Clear();

        var reloadedReq = await db.ConsolidatedPaymentRequests.Include(x => x.Allocations).SingleAsync(x => x.Id == req.Id);
        Assert.Equal(ConsolidatedPaymentStatus.Rejected, reloadedReq.Status);
        Assert.Equal("Mutasi rekening belum masuk", reloadedReq.RejectionReason);
        Assert.Equal("admin", reloadedReq.ResolvedByUserId);
        Assert.NotNull(reloadedReq.ResolvedAt);
        Assert.Empty(reloadedReq.Allocations);

        var dbP1 = await db.TransactionParticipants.SingleAsync(x => x.Id == p1.ParticipantId);
        Assert.Equal(ParticipantPaymentStatus.Unpaid, dbP1.PaymentStatus);
        Assert.Equal(0m, dbP1.PaidAmount);
        Assert.Equal(50_000m, dbP1.RemainingAmount);

        Assert.True(await db.UserNotifications.AnyAsync(x =>
            x.UserId == "member1" &&
            x.ConsolidatedPaymentRequestId == req.Id &&
            x.Type == NotificationType.ConsolidatedPaymentRejected));
    }

    [Fact]
    public async Task SequentialDoubleConfirm_IsBlockedAndDoesNotDuplicateAllocations()
    {
        var p1 = await SeedTransactionAsync("TRX-DC1", "Cafe", "admin", "member1", 40_000m, new DateOnly(2026, 10, 1));
        var service = CreateService();
        var submit = await service.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(12, 34, 56));
        var req = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == submit.RequestId!.Value);

        var first = await service.ConfirmRequestAsync(new ConfirmConsolidatedRequestInput(req.Id, req.RowVersion, 40_000m), "admin", true);
        Assert.True(first.Succeeded);

        var second = await service.ConfirmRequestAsync(new ConfirmConsolidatedRequestInput(req.Id, req.RowVersion, 40_000m), "admin", true);
        Assert.False(second.Succeeded);
        Assert.Equal("ConsolidatedRequestAlreadyProcessed", second.MessageKey);

        Assert.Equal(1, await db.ConsolidatedPaymentAllocations.CountAsync(x => x.ParticipantId == p1.ParticipantId));
    }

    [Fact]
    public async Task ConcurrentConfirmations_AgainstRealSqliteDatabase_AllowOnlySingleConfirmation()
    {
        var dbPath = Path.Combine(tempRoot, "concurrent-fifo.db");
        var connString = $"Data Source={dbPath};Foreign Keys=True";
        long requestId;
        int rowVersion;
        long participantId;

        await using (var setupDb = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connString).Options))
        {
            await setupDb.Database.EnsureCreatedAsync();
            setupDb.Users.AddRange(
                new ApplicationUser { Id = "admin", UserName = "admin", DisplayName = "Admin" },
                new ApplicationUser { Id = "member1", UserName = "member1", DisplayName = "Member" });
            var participant = new TransactionParticipant
            {
                Name = "Member",
                Amount = 50_000m,
                AccountLink = new ParticipantAccountLink { UserId = "member1", LinkedAt = DateTimeOffset.UtcNow }
            };
            setupDb.Transactions.Add(new BillTransaction
            {
                TransactionNumber = "TRX-CONCURRENT-1",
                MerchantName = "Mart",
                UploadedByUserId = "admin",
                GrandTotal = 50_000m,
                Status = TransactionStatus.Unpaid,
                TransactionDate = new DateOnly(2026, 10, 1),
                Participants = [participant]
            });
            await setupDb.SaveChangesAsync();
            participantId = participant.Id;

            var svc = new MemberBalanceService(setupDb, calculator, proofStorage);
            var stored = await StoreImageAsync(91, 92, 93);
            var submit = await svc.SubmitConsolidatedProofAsync("member1", stored);
            Assert.True(submit.Succeeded);
            var req = await setupDb.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == submit.RequestId!.Value);
            requestId = req.Id;
            rowVersion = req.RowVersion;
        }

        try
        {
            await using var dbA = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connString).Options);
            await using var dbB = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connString).Options);
            var svcA = new MemberBalanceService(dbA, calculator, proofStorage);
            var svcB = new MemberBalanceService(dbB, calculator, proofStorage);

            var input = new ConfirmConsolidatedRequestInput(requestId, rowVersion, 50_000m);
            var taskA = Task.Run(() => svcA.ConfirmRequestAsync(input, "admin", true));
            var taskB = Task.Run(() => svcB.ConfirmRequestAsync(input, "admin", true));
            var results = await Task.WhenAll(taskA, taskB);

            Assert.Equal(1, results.Count(r => r.Succeeded));
            Assert.Equal(1, results.Count(r => !r.Succeeded && r.MessageKey == "ConsolidatedRequestAlreadyProcessed"));

            await using var verifyDb = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connString).Options);
            var p = await verifyDb.TransactionParticipants.AsNoTracking().SingleAsync(x => x.Id == participantId);
            Assert.Equal(50_000m, p.PaidAmount);
            Assert.Equal(ParticipantPaymentStatus.Paid, p.PaymentStatus);
            Assert.Equal(1, await verifyDb.ConsolidatedPaymentAllocations.CountAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    [Fact]
    public async Task DuplicateProofDetection_BlocksIdenticalPendingAndFlagsReusedConfirmedOrReference()
    {
        await SeedTransactionAsync("TRX-DP1", "Store 1", "admin", "member1", 100_000m, new DateOnly(2026, 10, 1));
        await SeedTransactionAsync("TRX-DP2", "Store 2", "admin", "member2", 100_000m, new DateOnly(2026, 10, 2));

        var service = CreateService(new StubAiPaymentProofService(new PaymentProofAiResult
        {
            Amount = 20_000m,
            Currency = "IDR",
            ReferenceNumber = "REF-DUP-777",
            Confidence = 0.90m
        }));

        var proofBytes = CreatePngBytes(55, 66, 77);
        var submit1 = await service.SubmitConsolidatedProofAsync("member1", await StorePngBytesAsync(proofBytes, "proof1.png"));
        Assert.True(submit1.Succeeded);

        // Same member uploading identical proof hash while first request is still pending -> rejected immediately.
        var duplicatePending = await service.SubmitConsolidatedProofAsync("member1", await StorePngBytesAsync(proofBytes, "proof1-again.png"));
        Assert.False(duplicatePending.Succeeded);
        Assert.Equal("DuplicatePendingProof", duplicatePending.MessageKey);

        // Confirm first request.
        var req1 = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == submit1.RequestId!.Value);
        Assert.True((await service.ConfirmRequestAsync(new ConfirmConsolidatedRequestInput(req1.Id, req1.RowVersion, 20_000m), "admin", true)).Succeeded);

        // Re-upload of identical confirmed image -> flagged as suspicious duplicate and requires explicit confirmation checkbox.
        var submitConfirmedDup = await service.SubmitConsolidatedProofAsync("member1", await StorePngBytesAsync(proofBytes, "proof1-reused.png"));
        Assert.True(submitConfirmedDup.Succeeded);
        var dupReq = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == submitConfirmedDup.RequestId!.Value);
        Assert.True(dupReq.IsDuplicateProofFlagged);
        Assert.Equal(req1.Id, dupReq.DuplicateOfRequestId);

        var blockedConfirm = await service.ConfirmRequestAsync(
            new ConfirmConsolidatedRequestInput(dupReq.Id, dupReq.RowVersion, 20_000m, AllowDuplicateConfirmation: false),
            "admin",
            true);
        Assert.False(blockedConfirm.Succeeded);
        Assert.Equal("DuplicateProofConfirmationRequired", blockedConfirm.MessageKey);

        var allowedConfirm = await service.ConfirmRequestAsync(
            new ConfirmConsolidatedRequestInput(dupReq.Id, dupReq.RowVersion, 20_000m, AllowDuplicateConfirmation: true),
            "admin",
            true);
        Assert.True(allowedConfirm.Succeeded);

        // Distinct image for member2 reusing same AI reference number REF-DUP-777 -> also flagged!
        var refDupSubmit = await service.SubmitConsolidatedProofAsync("member2", await StoreImageAsync(200, 10, 10));
        Assert.True(refDupSubmit.Succeeded);
        var refDupReq = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == refDupSubmit.RequestId!.Value);
        Assert.True(refDupReq.IsDuplicateProofFlagged);
    }

    [Fact]
    public async Task LateConfirmedDuplicateHash_DetectedAtConfirmTime_PersistsFlagBeforeBlocking()
    {
        await SeedTransactionAsync("TRX-LD1", "Shop A", "admin", "member1", 30_000m, new DateOnly(2026, 10, 1));
        await SeedTransactionAsync("TRX-LD2", "Shop B", "admin", "member2", 30_000m, new DateOnly(2026, 10, 2));

        var service = CreateService();
        var sharedImage = CreatePngBytes(111, 122, 133);

        var submitA = await service.SubmitConsolidatedProofAsync("member1", await StorePngBytesAsync(sharedImage, "a.png"));
        var submitB = await service.SubmitConsolidatedProofAsync("member2", await StorePngBytesAsync(sharedImage, "b.png"));
        Assert.True(submitA.Succeeded);
        Assert.True(submitB.Succeeded);

        var reqA = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == submitA.RequestId!.Value);
        var reqB = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == submitB.RequestId!.Value);
        Assert.False(reqB.IsDuplicateProofFlagged);

        Assert.True((await service.ConfirmRequestAsync(new ConfirmConsolidatedRequestInput(reqA.Id, reqA.RowVersion, 30_000m), "admin", true)).Succeeded);

        // Confirming reqB without AllowDuplicateConfirmation detects reqA, persists IsDuplicateProofFlagged, and stays Pending.
        var blockedB = await service.ConfirmRequestAsync(
            new ConfirmConsolidatedRequestInput(reqB.Id, reqB.RowVersion, 30_000m, AllowDuplicateConfirmation: false),
            "admin",
            true);
        Assert.False(blockedB.Succeeded);
        Assert.Equal("DuplicateProofConfirmationRequired", blockedB.MessageKey);

        db.ChangeTracker.Clear();
        reqB = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == reqB.Id);
        Assert.Equal(ConsolidatedPaymentStatus.Pending, reqB.Status);
        Assert.True(reqB.IsDuplicateProofFlagged);
        Assert.Equal(reqA.Id, reqB.DuplicateOfRequestId);
    }

    [Fact]
    public async Task OverpaymentProtection_BlocksSilentlyDroppingExcessAndAuditsExplicitCap()
    {
        var p1 = await SeedTransactionAsync("TRX-OV1", "Cafe", "admin", "member1", 80_000m, new DateOnly(2026, 10, 1));
        var service = CreateService();
        var submit = await service.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(5, 100, 5));
        var req = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == submit.RequestId!.Value);

        var blocked = await service.ConfirmRequestAsync(
            new ConfirmConsolidatedRequestInput(req.Id, req.RowVersion, 100_000m, OverpaymentHandling.None),
            "admin",
            true);
        Assert.False(blocked.Succeeded);
        Assert.Equal("OverpaymentRequiresDecision", blocked.MessageKey);
        Assert.Equal(20_000m, blocked.ExcessAmount);
        Assert.Equal(80_000m, blocked.AvailableOutstanding);

        db.ChangeTracker.Clear();
        Assert.Equal(ParticipantPaymentStatus.Unpaid, (await db.TransactionParticipants.SingleAsync(x => x.Id == p1.ParticipantId)).PaymentStatus);

        var capped = await service.ConfirmRequestAsync(
            new ConfirmConsolidatedRequestInput(req.Id, req.RowVersion, 100_000m, OverpaymentHandling.CapToOutstanding),
            "admin",
            true);
        Assert.True(capped.Succeeded);
        Assert.Equal(20_000m, capped.ExcessAmount);
        Assert.Equal(0m, capped.AvailableOutstanding);

        db.ChangeTracker.Clear();
        var reloadedReq = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == req.Id);
        Assert.Equal(100_000m, reloadedReq.RequestedFinalAmount);
        Assert.Equal(80_000m, reloadedReq.ConfirmedAmount);
        Assert.Equal(20_000m, reloadedReq.OverpaymentExcessAmount);
        Assert.Equal(nameof(OverpaymentHandling.CapToOutstanding), reloadedReq.OverpaymentDecision);
        Assert.Equal(ParticipantPaymentStatus.Paid, (await db.TransactionParticipants.SingleAsync(x => x.Id == p1.ParticipantId)).PaymentStatus);
    }

    [Fact]
    public async Task AiExtractionStatuses_AndManualAmountEdit_AreAuditedAccurately()
    {
        await SeedTransactionAsync("TRX-AI1", "Resto", "admin", "member1", 90_000m, new DateOnly(2026, 10, 1));

        // 1. ManualOnly (no AI service injected / inactive in production)
        var manualRes = await CreateService().SubmitConsolidatedProofAsync("member1", await StoreImageAsync(1, 1, 1));
        var manualReq = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == manualRes.RequestId!.Value);
        Assert.Equal(AiExtractionStatus.ManualOnly, manualReq.AiExtractionStatus);
        Assert.True(manualReq.AiNeedsReview);

        // 2. Unreadable (null amount)
        var unreadableSvc = CreateService(new StubAiPaymentProofService(new PaymentProofAiResult
        {
            Amount = null,
            Confidence = 0.25m,
            NeedsReview = true,
            Warnings = ["Amount obscured"]
        }));
        var unreadableRes = await unreadableSvc.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(2, 2, 2));
        var unreadableReq = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == unreadableRes.RequestId!.Value);
        Assert.Equal(AiExtractionStatus.Unreadable, unreadableReq.AiExtractionStatus);

        // 3. LowConfidence (< 0.75)
        var lowSvc = CreateService(new StubAiPaymentProofService(new PaymentProofAiResult
        {
            Amount = 40_000m,
            Confidence = 0.55m,
            NeedsReview = true,
            Warnings = ["Cropped text"]
        }));
        var lowRes = await lowSvc.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(3, 3, 3));
        var lowReq = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == lowRes.RequestId!.Value);
        Assert.Equal(AiExtractionStatus.LowConfidence, lowReq.AiExtractionStatus);

        // 4. Failed (AiServiceException)
        var failSvc = CreateService(new FailingAiPaymentProofService());
        var failRes = await failSvc.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(4, 4, 4));
        var failReq = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == failRes.RequestId!.Value);
        Assert.Equal(AiExtractionStatus.Failed, failReq.AiExtractionStatus);
        Assert.Contains("AI timeout", failReq.AiErrorMessage);

        // 5. Succeeded + Manual amount adjustment preserves both AI amount and Confirmed amount
        var okSvc = CreateService(new StubAiPaymentProofService(new PaymentProofAiResult
        {
            Amount = 50_000m,
            Confidence = 0.96m,
            NeedsReview = false
        }));
        var okRes = await okSvc.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(5, 5, 5));
        var okReq = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == okRes.RequestId!.Value);
        Assert.Equal(AiExtractionStatus.Succeeded, okReq.AiExtractionStatus);

        var previewEdited = await okSvc.PreviewAllocationAsync("member1", 55_000m, "IDR", okReq.Id, "admin", true);
        Assert.True(previewEdited.Succeeded);
        Assert.True(previewEdited.AmountDiffersFromAi);

        var confirmed = await okSvc.ConfirmRequestAsync(new ConfirmConsolidatedRequestInput(okReq.Id, okReq.RowVersion, 55_000m), "admin", true);
        Assert.True(confirmed.Succeeded);
        db.ChangeTracker.Clear();

        var reloadedOk = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == okReq.Id);
        Assert.Equal(50_000m, reloadedOk.AiExtractedAmount);
        Assert.Equal(55_000m, reloadedOk.RequestedFinalAmount);
        Assert.Equal(55_000m, reloadedOk.ConfirmedAmount);
        Assert.True(reloadedOk.WasAmountManuallyAdjusted);
    }

    [Fact]
    public async Task AuthorizationScope_AdminGlobalVsModeratorOwnTransactionsOnly()
    {
        var adminBill = await SeedTransactionAsync("TRX-SC-ADM", "Admin Bill", "admin", "member1", 30_000m, new DateOnly(2026, 10, 1));
        var mod1Bill = await SeedTransactionAsync("TRX-SC-MOD1", "Mod1 Bill", "mod1", "member1", 40_000m, new DateOnly(2026, 10, 5));
        await SeedTransactionAsync("TRX-SC-MOD2", "Mod2 Member2 Bill", "mod2", "member2", 25_000m, new DateOnly(2026, 10, 2));

        var service = CreateService();

        // Overview scope: mod1 sees only member1's 40_000 bill, NOT admin's 30_000 or member2.
        var mod1Overview = await service.GetOverviewAsync("mod1", isAdmin: false);
        var mod1MemberRow = Assert.Single(mod1Overview.Members);
        Assert.Equal("member1", mod1MemberRow.MemberUserId);
        Assert.Equal(40_000m, mod1MemberRow.OutstandingBalance);
        Assert.Equal(1, mod1MemberRow.ActiveBillCount);

        // Admin sees both member1 (70_000) and member2 (25_000).
        var adminOverview = await service.GetOverviewAsync("admin", isAdmin: true);
        Assert.Equal(2, adminOverview.Members.Count);
        Assert.Equal(95_000m, adminOverview.TotalOutstandingBalance);

        // mod1 cannot open member2 detail or record cash against member2.
        Assert.Null(await service.GetMemberDetailAsync("member2", "mod1", isAdmin: false));
        var deniedCash = await service.RecordCashPaymentAsync(
            new RecordCashPaymentInput("member2", 10_000m, DateOnly.FromDateTime(DateTime.Today)),
            "mod1",
            isAdmin: false);
        Assert.False(deniedCash.Succeeded);

        // Member1 submits consolidated proof -> mod1 confirming 40_000 touches ONLY mod1Bill, never adminBill (even though adminBill is older!).
        var submit = await service.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(10, 90, 200));
        var req = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == submit.RequestId!.Value);

        var mod1Confirm = await service.ConfirmRequestAsync(new ConfirmConsolidatedRequestInput(req.Id, req.RowVersion, 40_000m), "mod1", isAdmin: false);
        Assert.True(mod1Confirm.Succeeded);
        db.ChangeTracker.Clear();

        Assert.Equal(ParticipantPaymentStatus.Paid, (await db.TransactionParticipants.SingleAsync(x => x.Id == mod1Bill.ParticipantId)).PaymentStatus);
        Assert.Equal(ParticipantPaymentStatus.Unpaid, (await db.TransactionParticipants.SingleAsync(x => x.Id == adminBill.ParticipantId)).PaymentStatus);
    }

    [Fact]
    public async Task ExistingSingleBillPaymentWorkflow_StillWorksAndPreventsReopeningConsolidatedParticipant()
    {
        var single = await SeedTransactionAsync("TRX-LEG-1", "Single Cafe", "mod1", "member2", 20_000m, new DateOnly(2026, 10, 1));
        var fifo = await SeedTransactionAsync("TRX-FIFO-1", "Fifo Cafe", "mod1", "member1", 20_000m, new DateOnly(2026, 10, 2));

        var legacyWorkflow = new PaymentWorkflowService(db);
        Assert.True((await legacyWorkflow.SubmitClaimAsync(single.ParticipantId, "member2")).Succeeded);
        Assert.True((await legacyWorkflow.ConfirmAsync(single.ParticipantId, "mod1", isAdmin: false)).Succeeded);
        Assert.True((await legacyWorkflow.ReopenAsync(single.ParticipantId, "mod1", isAdmin: false, "Batal")).Succeeded);

        // Confirm via FIFO for member1, then verify single-bill ReopenAsync refuses cleanly.
        var balanceService = CreateService();
        var submit = await balanceService.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(22, 44, 66));
        var req = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == submit.RequestId!.Value);
        Assert.True((await balanceService.ConfirmRequestAsync(new ConfirmConsolidatedRequestInput(req.Id, req.RowVersion, 20_000m), "mod1", false)).Succeeded);

        var reopenBlocked = await legacyWorkflow.ReopenAsync(fifo.ParticipantId, "mod1", isAdmin: false, "Try reopen");
        Assert.False(reopenBlocked.Succeeded);
        Assert.Equal("CannotReopenConsolidatedPayment", reopenBlocked.MessageKey);
    }

    private MemberBalanceService CreateService(IAiPaymentProofService? ai = null) =>
        new(db, calculator, proofStorage, ai);

    private async Task<(long TransactionId, long ParticipantId)> SeedTransactionAsync(
        string trxNumber,
        string merchant,
        string uploaderId,
        string memberId,
        decimal amount,
        DateOnly effectiveDate)
    {
        var participant = new TransactionParticipant
        {
            Name = memberId,
            Amount = amount,
            PaidAmount = 0m,
            PaymentStatus = ParticipantPaymentStatus.Unpaid,
            AccountLink = new ParticipantAccountLink { UserId = memberId, LinkedAt = DateTimeOffset.UtcNow }
        };
        var tx = new BillTransaction
        {
            TransactionNumber = trxNumber,
            MerchantName = merchant,
            UploadedByUserId = uploaderId,
            CurrencyCode = "IDR",
            ReportingCurrencyCode = "IDR",
            ExchangeRateToReporting = 1m,
            Subtotal = amount,
            GrandTotal = amount,
            Status = TransactionStatus.Unpaid,
            TransactionDate = effectiveDate,
            CreatedAt = new DateTimeOffset(effectiveDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            UploadDate = new DateTimeOffset(effectiveDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            Participants = [participant]
        };
        db.Transactions.Add(tx);
        await db.SaveChangesAsync();
        return (tx.Id, participant.Id);
    }

    private async Task<StoredPaymentProof> StoreImageAsync(byte r, byte g, byte b)
        => await StorePngBytesAsync(CreatePngBytes(r, g, b), $"proof-{r}-{g}-{b}.png");

    private async Task<StoredPaymentProof> StorePngBytesAsync(byte[] bytes, string fileName)
    {
        await using var ms = new MemoryStream(bytes);
        var formFile = new FormFile(ms, 0, bytes.Length, "proofImage", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/png"
        };
        return await proofStorage.StoreAsync(formFile);
    }

    private static byte[] CreatePngBytes(byte r, byte g, byte b)
    {
        using var image = new MagickImage(MagickColor.FromRgb(r, g, b), 8, 8);
        using var ms = new MemoryStream();
        image.Write(ms, MagickFormat.Png);
        return ms.ToArray();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        db.Dispose();
        connection.Dispose();
        if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
    }

    private sealed class StubAiPaymentProofService(PaymentProofAiResult result) : IAiPaymentProofService
    {
        public Task<(PaymentProofAiResult Result, string RawResponse)> AnalyzePaymentProofAsync(
            ReceiptImageInput image,
            CancellationToken cancellationToken = default)
            => Task.FromResult((result, JsonSerializer.Serialize(result)));
    }

    private sealed class FailingAiPaymentProofService : IAiPaymentProofService
    {
        public Task<(PaymentProofAiResult Result, string RawResponse)> AnalyzePaymentProofAsync(
            ReceiptImageInput image,
            CancellationToken cancellationToken = default)
            => throw new AiServiceException("AI timeout simulated");

        public Task<(ReceiptAiResult Result, string RawResponse)> AnalyzeAsync(
            IReadOnlyList<ReceiptImageInput> images, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "Splitbill";
        public string EnvironmentName { get; set; } = "Testing";
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
