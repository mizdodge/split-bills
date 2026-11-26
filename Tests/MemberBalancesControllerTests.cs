using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using ImageMagick;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Splitbill.Controllers;
using Splitbill.Data;
using Splitbill.Models;
using Splitbill.Services;
using Splitbill.ViewModels;

namespace Splitbill.Tests;

public sealed class MemberBalancesControllerTests : IDisposable
{
    private readonly SqliteConnection connection = new("Data Source=:memory:;Foreign Keys=True");
    private readonly ApplicationDbContext db;
    private readonly UserManager<ApplicationUser> users;
    private readonly string tempRoot = Path.Combine(Path.GetTempPath(), "Splitbill-mb-ctrl-" + Guid.NewGuid().ToString("N"));
    private readonly PaymentProofStorageService proofStorage;
    private readonly SplitBillCalculator calculator = new();

    public MemberBalancesControllerTests()
    {
        connection.Open();
        db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        db.Database.EnsureCreated();
        users = new UserManager<ApplicationUser>(
            new UserStore<ApplicationUser>(db),
            Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            [], [],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            null!,
            NullLogger<UserManager<ApplicationUser>>.Instance);

        Directory.CreateDirectory(tempRoot);
        proofStorage = new PaymentProofStorageService(new TestEnvironment { ContentRootPath = tempRoot });

        db.Users.AddRange(
            new ApplicationUser { Id = "admin", UserName = "admin", DisplayName = "Admin" },
            new ApplicationUser { Id = "mod1", UserName = "mod1", DisplayName = "Moderator 1" },
            new ApplicationUser { Id = "member1", UserName = "member1", DisplayName = "Budi Alpha" },
            new ApplicationUser { Id = "member2", UserName = "member2", DisplayName = "Siti Beta" });
        db.SaveChanges();
        db.ChangeTracker.Clear();
    }

    [Fact]
    public void ControllerAndMutations_EnforceRolesPostAndAntiforgery()
    {
        var authorize = typeof(MemberBalancesController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(authorize);
        Assert.Equal($"{DatabaseSeeder.AdminRole},{DatabaseSeeder.ModeratorRole}", authorize!.Roles);

        foreach (var methodName in new[]
                 {
                     nameof(MemberBalancesController.PreviewAllocation),
                     nameof(MemberBalancesController.Confirm),
                     nameof(MemberBalancesController.Reject),
                     nameof(MemberBalancesController.RecordCash)
                 })
        {
            var method = typeof(MemberBalancesController).GetMethod(methodName);
            Assert.NotNull(method);
            Assert.NotNull(method!.GetCustomAttribute<HttpPostAttribute>());
            Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        }

        var submitConsolidated = typeof(MyBillsController).GetMethod(nameof(MyBillsController.SubmitConsolidatedPayment));
        Assert.NotNull(submitConsolidated);
        Assert.NotNull(submitConsolidated!.GetCustomAttribute<HttpPostAttribute>());
        Assert.NotNull(submitConsolidated.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
    }

    [Fact]
    public async Task Index_SortsFiltersSearchesAndScopesModeratorCorrectly()
    {
        // member1: mod1 (25_000) + admin (50_000) => 75_000 Admin, 25_000 Mod1
        await SeedBillAsync("TRX-M1-1", "Store 1", "mod1", "member1", 25_000m, new DateOnly(2026, 10, 5));
        await SeedBillAsync("TRX-M1-2", "Store 2", "admin", "member1", 50_000m, new DateOnly(2026, 10, 1));
        // member2: admin only (90_000)
        await SeedBillAsync("TRX-M2-1", "Store 3", "admin", "member2", 90_000m, new DateOnly(2026, 10, 3));

        // Admin sees member2 (90k) first, then member1 (75k).
        var adminView = Assert.IsType<ViewResult>(await BalancesController("admin", isAdmin: true).Index(null, null, null, default));
        var adminModel = Assert.IsType<MemberBalancesIndexViewModel>(adminView.Model);
        Assert.Equal(165_000m, adminModel.TotalOutstandingBalance);
        Assert.Equal(2, adminModel.Members.Count);
        Assert.Equal("member2", adminModel.Members[0].MemberUserId);
        Assert.Equal("member1", adminModel.Members[1].MemberUserId);

        // Search filters by name
        var searchView = Assert.IsType<ViewResult>(await BalancesController("admin", isAdmin: true).Index("Budi", null, null, default));
        var searchModel = Assert.IsType<MemberBalancesIndexViewModel>(searchView.Model);
        var onlyBudi = Assert.Single(searchModel.Members);
        Assert.Equal("member1", onlyBudi.MemberUserId);

        // Moderator sees only member1's 25_000 scoped bill, not member2.
        var modView = Assert.IsType<ViewResult>(await BalancesController("mod1", isAdmin: false).Index(null, null, null, default));
        var modModel = Assert.IsType<MemberBalancesIndexViewModel>(modView.Model);
        Assert.Equal(25_000m, modModel.TotalOutstandingBalance);
        var scopedMember = Assert.Single(modModel.Members);
        Assert.Equal("member1", scopedMember.MemberUserId);
        Assert.Equal(25_000m, scopedMember.OutstandingBalance);
    }

    [Fact]
    public async Task Details_EnforcesModeratorScopeAndReturnsNotFoundForOtherMembers()
    {
        await SeedBillAsync("TRX-D-ADM", "Admin Place", "admin", "member2", 60_000m, new DateOnly(2026, 10, 1));
        await SeedBillAsync("TRX-D-MOD", "Mod Place", "mod1", "member1", 30_000m, new DateOnly(2026, 10, 2));

        Assert.IsType<NotFoundResult>(await BalancesController("mod1", isAdmin: false).Details("member2", default));

        var ok = Assert.IsType<ViewResult>(await BalancesController("mod1", isAdmin: false).Details("member1", default));
        var vm = Assert.IsType<MemberBalanceDetailViewModel>(ok.Model);
        Assert.Equal("member1", vm.Detail.MemberUserId);
        Assert.Single(vm.Detail.OutstandingBills);
        Assert.Equal(30_000m, vm.Detail.OutstandingBalance);
    }

    [Fact]
    public async Task PreviewAllocation_ReturnsFifoBreakdownAiDiffAndOverpaymentFlags()
    {
        await SeedBillAsync("TRX-PV-1", "Old Shop", "admin", "member1", 30_000m, new DateOnly(2026, 10, 1));
        await SeedBillAsync("TRX-PV-2", "New Shop", "admin", "member1", 50_000m, new DateOnly(2026, 10, 2));

        var svc = CreateBalanceService(new StubAiPaymentProofService(new PaymentProofAiResult { Amount = 45_000m, Confidence = 0.9m }));
        var submit = await svc.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(10, 10, 10));

        var ctrl = BalancesController("admin", isAdmin: true);
        var jsonResult = Assert.IsType<JsonResult>(await ctrl.PreviewAllocation(
            new FifoPreviewInput { MemberUserId = "member1", RequestId = submit.RequestId, Amount = 100_000m, CurrencyCode = "IDR" },
            default));

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(jsonResult.Value));
        var root = doc.RootElement;
        Assert.True(root.GetProperty("succeeded").GetBoolean());
        Assert.True(root.GetProperty("amountDiffersFromAi").GetBoolean());
        Assert.True(root.GetProperty("isOverpayment").GetBoolean());
        var items = root.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal("TRX-PV-1", items[0].GetProperty("TransactionNumber").GetString());
        Assert.Equal("Paid", items[0].GetProperty("statusAfter").GetString());
        Assert.Equal("TRX-PV-2", items[1].GetProperty("TransactionNumber").GetString());
        Assert.Equal("Paid", items[1].GetProperty("statusAfter").GetString());
    }

    [Fact]
    public async Task ConfirmRejectRecordCash_HandleRedirectsAndOpenRedirectProtection()
    {
        await SeedBillAsync("TRX-ACT-1", "Warung A", "admin", "member1", 30_000m, new DateOnly(2026, 10, 1));
        await SeedBillAsync("TRX-ACT-2", "Warung B", "admin", "member1", 50_000m, new DateOnly(2026, 10, 2));

        var svc = CreateBalanceService();
        var s1 = await svc.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(1, 2, 3));
        var r1 = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == s1.RequestId!.Value);

        // External returnUrl must be ignored and redirected safely to Index.
        var confirmCtrl = BalancesController("admin", isAdmin: true);
        var confirmRedirect = Assert.IsType<RedirectToActionResult>(await confirmCtrl.Confirm(
            new ConfirmConsolidatedPaymentViewModel { RequestId = r1.Id, ExpectedRowVersion = r1.RowVersion, FinalAmount = 30_000m },
            returnUrl: "https://evil.example/steal",
            default));
        Assert.Equal("Index", confirmRedirect.ActionName);
        Assert.True(confirmCtrl.TempData.ContainsKey("Success"));

        // Local returnUrl redirects cleanly via LocalRedirectResult on Reject.
        var s2 = await svc.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(4, 5, 6));
        var r2 = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == s2.RequestId!.Value);
        var rejectCtrl = BalancesController("admin", isAdmin: true);
        var rejectRedirect = Assert.IsType<LocalRedirectResult>(await rejectCtrl.Reject(
            new RejectConsolidatedPaymentViewModel { RequestId = r2.Id, ExpectedRowVersion = r2.RowVersion, Reason = "Buram" },
            returnUrl: "/MemberBalances/Details/member1",
            default));
        Assert.Equal("/MemberBalances/Details/member1", rejectRedirect.Url);
        Assert.True(rejectCtrl.TempData.ContainsKey("Success"));

        // RecordCash redirects to Details/member1 and settles remaining 50_000.
        var cashCtrl = BalancesController("admin", isAdmin: true);
        var cashRedirect = Assert.IsType<RedirectToActionResult>(await cashCtrl.RecordCash(
            new RecordCashPaymentViewModel
            {
                MemberUserId = "member1",
                Amount = 50_000m,
                ReceivedDate = DateOnly.FromDateTime(DateTime.Today),
                CurrencyCode = "IDR",
                Note = "Lunas cash"
            },
            default));
        Assert.Equal("Details", cashRedirect.ActionName);
        Assert.True(cashCtrl.TempData.ContainsKey("Success"));
    }

    [Fact]
    public async Task ProofEndpoints_ServeAuthorizedUsersAndDenyUnauthorizedUsers()
    {
        await SeedBillAsync("TRX-PRF-1", "Admin Shop", "admin", "member1", 30_000m, new DateOnly(2026, 10, 1));
        var svc = CreateBalanceService();
        var submit = await svc.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(80, 90, 100));
        var reqId = submit.RequestId!.Value;

        // Admin downloads protected proof with security headers.
        var adminCtrl = BalancesController("admin", isAdmin: true);
        var adminFile = Assert.IsType<PhysicalFileResult>(await adminCtrl.Proof(reqId, default));
        Assert.Equal("nosniff", adminCtrl.Response.Headers["X-Content-Type-Options"]);
        Assert.Equal("no-store", adminCtrl.Response.Headers["Cache-Control"]);
        Assert.StartsWith(Path.Combine(tempRoot, "App_Data", "payment-proofs"), adminFile.FileName, StringComparison.OrdinalIgnoreCase);

        // Moderator with NO bills for member1 is denied (404).
        Assert.IsType<NotFoundResult>(await BalancesController("mod1", isAdmin: false).Proof(reqId, default));

        // Member1 accesses own proof via MyBillsController.ConsolidatedProof; member2 is denied (404).
        var ownFile = Assert.IsType<PhysicalFileResult>(await MyBillsCtrl("member1").ConsolidatedProof(reqId, default));
        Assert.Equal(adminFile.FileName, ownFile.FileName);
        Assert.IsType<NotFoundResult>(await MyBillsCtrl("member2").ConsolidatedProof(reqId, default));
    }

    [Fact]
    public async Task MyBills_SubmitConsolidatedPayment_StoresProtectedProofAndCleansUpOnDuplicatePending()
    {
        await SeedBillAsync("TRX-SUB-1", "Coffee Shop", "admin", "member1", 25_000m, new DateOnly(2026, 10, 1));
        var pngBytes = CreatePngBytes(15, 25, 35);

        await using var ms1 = new MemoryStream(pngBytes);
        var file1 = new FormFile(ms1, 0, pngBytes.Length, "ProofImage", "bukti.png")
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/png"
        };
        var ctrl1 = MyBillsCtrl("member1");
        var redirect1 = Assert.IsType<RedirectToActionResult>(await ctrl1.SubmitConsolidatedPayment(
            new ConsolidatedPaymentUploadViewModel { ProofImage = file1, CurrencyCode = "IDR", Note = "Bayar semua" },
            default));
        Assert.Equal("Index", redirect1.ActionName);
        Assert.True(ctrl1.TempData.ContainsKey("Success"));

        var filesAfterFirst = Directory.GetFiles(Path.Combine(tempRoot, "App_Data", "payment-proofs"));
        Assert.Single(filesAfterFirst);

        // Duplicate upload while pending must fail and remove the orphaned file cleanly.
        await using var ms2 = new MemoryStream(pngBytes);
        var file2 = new FormFile(ms2, 0, pngBytes.Length, "ProofImage", "bukti-dup.png")
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/png"
        };
        var ctrl2 = MyBillsCtrl("member1");
        var redirect2 = Assert.IsType<RedirectToActionResult>(await ctrl2.SubmitConsolidatedPayment(
            new ConsolidatedPaymentUploadViewModel { ProofImage = file2, CurrencyCode = "IDR" },
            default));
        Assert.Equal("Index", redirect2.ActionName);
        Assert.True(ctrl2.TempData.ContainsKey("Error"));

        var filesAfterSecond = Directory.GetFiles(Path.Combine(tempRoot, "App_Data", "payment-proofs"));
        Assert.Single(filesAfterSecond);
    }

    [Fact]
    public async Task PaymentsController_Approvals_IncludesBothConsolidatedFifoAndSingleBillApprovalsWithScope()
    {
        // Admin bill for member1 (30_000) + Mod1 bill for member1 (25_000) + Admin bill for member2 (40_000)
        await SeedBillAsync("TRX-APP-ADM1", "Admin Store", "admin", "member1", 30_000m, new DateOnly(2026, 10, 1));
        await SeedBillAsync("TRX-APP-MOD1", "Mod1 Store", "mod1", "member1", 25_000m, new DateOnly(2026, 10, 2));
        await SeedBillAsync("TRX-APP-ADM2", "Admin Store 2", "admin", "member2", 40_000m, new DateOnly(2026, 10, 3));

        var svc = CreateBalanceService(new StubAiPaymentProofService(new PaymentProofAiResult { Amount = 45_000m, Confidence = 0.92m }));
        var c1 = await svc.SubmitConsolidatedProofAsync("member1", await StoreImageAsync(11, 22, 33));
        var c2 = await svc.SubmitConsolidatedProofAsync("member2", await StoreImageAsync(44, 55, 66));

        // Also submit a single-bill claim on mod1's bill for member1
        var modParticipantId = await db.TransactionParticipants
            .Where(x => x.Transaction!.TransactionNumber == "TRX-APP-MOD1")
            .Select(x => x.Id)
            .SingleAsync();
        var workflow = new PaymentWorkflowService(db);
        var singleClaim = await workflow.SubmitClaimAsync(modParticipantId, "member1", await StoreImageAsync(77, 88, 99));
        Assert.True(singleClaim.Succeeded);

        // Admin sees both consolidated requests (c1 & c2) and the single-bill claim
        var adminPaymentsCtrl = PaymentsCtrl("admin", isAdmin: true);
        var adminView = Assert.IsType<ViewResult>(await adminPaymentsCtrl.Approvals(focus: null, focusRequest: c1.RequestId, default));
        var adminModel = Assert.IsType<PaymentApprovalListViewModel>(adminView.Model);
        Assert.Equal(2, adminModel.TotalConsolidatedCount);
        Assert.Equal(2, adminModel.ConsolidatedRequests.Count);
        Assert.Equal(1, adminModel.TotalSingleBillCount);
        Assert.Single(adminModel.Approvals);
        Assert.Equal(c1.RequestId, adminModel.FocusRequestId);

        // Moderator mod1 sees ONLY member1's consolidated request (with 25_000 scoped balance) + member1's single-bill claim on mod1's transaction, NOT member2
        var modPaymentsCtrl = PaymentsCtrl("mod1", isAdmin: false);
        var modView = Assert.IsType<ViewResult>(await modPaymentsCtrl.Approvals(focus: null, focusRequest: null, default));
        var modModel = Assert.IsType<PaymentApprovalListViewModel>(modView.Model);
        Assert.Equal(1, modModel.TotalConsolidatedCount);
        var modConsolidated = Assert.Single(modModel.ConsolidatedRequests);
        Assert.Equal("member1", modConsolidated.MemberUserId);
        Assert.Equal(25_000m, modConsolidated.MemberOutstandingBalance);
        Assert.Equal(1, modModel.TotalSingleBillCount);
        Assert.Single(modModel.Approvals);

        // Confirming consolidated request from /Payments/Approvals redirects back to /Payments/Approvals
        var r1 = await db.ConsolidatedPaymentRequests.SingleAsync(x => x.Id == c1.RequestId!.Value);
        var confirmCtrl = BalancesController("admin", isAdmin: true);
        var redirectBack = Assert.IsType<LocalRedirectResult>(await confirmCtrl.Confirm(
            new ConfirmConsolidatedPaymentViewModel { RequestId = r1.Id, ExpectedRowVersion = r1.RowVersion, FinalAmount = 45_000m },
            returnUrl: "/Payments/Approvals",
            default));
        Assert.Equal("/Payments/Approvals", redirectBack.Url);
    }

    private PaymentsController PaymentsCtrl(string userId, bool isAdmin)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new(ClaimTypes.Role, isAdmin ? DatabaseSeeder.AdminRole : DatabaseSeeder.ModeratorRole)
        };
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        return new PaymentsController(db, users, new PaymentWorkflowService(db), proofStorage, new TestLocalizer(), CreateBalanceService())
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, new TestTempDataProvider()),
            Url = new TestUrlHelper()
        };
    }

    private MemberBalancesController BalancesController(string userId, bool isAdmin)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new(ClaimTypes.Role, isAdmin ? DatabaseSeeder.AdminRole : DatabaseSeeder.ModeratorRole)
        };
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        return new MemberBalancesController(users, CreateBalanceService(), proofStorage, new TestLocalizer())
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, new TestTempDataProvider()),
            Url = new TestUrlHelper()
        };
    }

    private MyBillsController MyBillsCtrl(string userId)
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], "test"))
        };
        return new MyBillsController(
            db,
            users,
            new PaymentWorkflowService(db),
            proofStorage,
            new TestLocalizer(),
            calculator,
            new TestEnvironment { ContentRootPath = tempRoot },
            shareExportService: null,
            memberBalanceService: CreateBalanceService())
        {
            ControllerContext = new ControllerContext { HttpContext = http },
            TempData = new TempDataDictionary(http, new TestTempDataProvider()),
            Url = new TestUrlHelper()
        };
    }

    private MemberBalanceService CreateBalanceService(IAiPaymentProofService? ai = null) =>
        new(db, calculator, proofStorage, ai);

    private async Task SeedBillAsync(
        string trxNumber,
        string merchant,
        string uploaderId,
        string memberId,
        decimal amount,
        DateOnly date)
    {
        db.Transactions.Add(new BillTransaction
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
            TransactionDate = date,
            CreatedAt = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            UploadDate = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            Participants =
            [
                new TransactionParticipant
                {
                    Name = memberId,
                    Amount = amount,
                    PaidAmount = 0m,
                    PaymentStatus = ParticipantPaymentStatus.Unpaid,
                    AccountLink = new ParticipantAccountLink { UserId = memberId, LinkedAt = DateTimeOffset.UtcNow }
                }
            ]
        });
        await db.SaveChangesAsync();
    }

    private async Task<StoredPaymentProof> StoreImageAsync(byte r, byte g, byte b)
    {
        var bytes = CreatePngBytes(r, g, b);
        await using var ms = new MemoryStream(bytes);
        var file = new FormFile(ms, 0, bytes.Length, "proofImage", $"proof-{r}-{g}-{b}.png")
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/png"
        };
        return await proofStorage.StoreAsync(file);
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
        users.Dispose();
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

    private sealed class TestTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private sealed class TestLocalizer : IStringLocalizer<SharedResource>
    {
        public LocalizedString this[string name] => new(name, name);
        public LocalizedString this[string name, params object[] arguments] => new(name, string.Format(CultureInfo.InvariantCulture, name, arguments));
        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];
        public IStringLocalizer WithCulture(CultureInfo culture) => this;
    }

    private sealed class TestUrlHelper : IUrlHelper
    {
        public ActionContext ActionContext { get; } = new();
        public string? Action(UrlActionContext actionContext) => "/" + actionContext.Controller + "/" + actionContext.Action;
        public string? Content(string? contentPath) => contentPath;
        public bool IsLocalUrl(string? url) => !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//") && !url.StartsWith("/\\");
        public string? Link(string? routeName, object? values) => "/";
        public string? RouteUrl(UrlRouteContext routeContext) => "/";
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
