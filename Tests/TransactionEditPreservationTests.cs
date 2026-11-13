using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Splitbill.Controllers;
using Splitbill.Data;
using Splitbill.Models;
using Splitbill.Services;
using Splitbill.ViewModels;

namespace Splitbill.Tests;

public sealed class TransactionEditPreservationTests : IDisposable
{
    private readonly SqliteConnection connection = new("Data Source=:memory:;Foreign Keys=True");
    private readonly ApplicationDbContext db;
    private readonly UserManager<ApplicationUser> users;

    public TransactionEditPreservationTests()
    {
        connection.Open();
        db = new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        db.Database.EnsureCreated();
        foreach (var id in new[] { "owner", "member", "other" })
            db.Users.Add(new ApplicationUser { Id = id, UserName = id, DisplayName = id });
        db.FoodPickupConfigurations.Add(new() { Id = 1, Enabled = true });
        db.FoodPickupEligibleUsers.AddRange(new FoodPickupEligibleUser { UserId = "owner" }, new FoodPickupEligibleUser { UserId = "member" });
        db.SaveChanges();
        users = new(new UserStore<ApplicationUser>(db), Options.Create(new IdentityOptions()), new PasswordHasher<ApplicationUser>(),
            [], [], new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(), null!, NullLogger<UserManager<ApplicationUser>>.Instance);
    }

    [Theory]
    [InlineData(SplitMethod.Equal, FoodPickupSelectionStrategy.WeightedRandom)]
    [InlineData(SplitMethod.ByItem, FoodPickupSelectionStrategy.WeightedRandom)]
    [InlineData(SplitMethod.Equal, FoodPickupSelectionStrategy.RoundRobin)]
    [InlineData(SplitMethod.ByItem, FoodPickupSelectionStrategy.RoundRobin)]
    [InlineData(SplitMethod.Equal, FoodPickupSelectionStrategy.Points)]
    [InlineData(SplitMethod.ByItem, FoodPickupSelectionStrategy.Points)]
    public async Task ReviewAndResaveKeepSelectionsWinnerAndOneEffectivePickup(SplitMethod method, FoodPickupSelectionStrategy strategy)
    {
        var id = await Seed(method, strategy);
        var before = await db.FoodPickupAssignments.AsNoTracking().SingleAsync();
        var balances = await new FoodPickupPointsService(db).GetBalancesAsync();
        var auditCount = await db.FoodPickupPointAudits.CountAsync();
        var oldParticipants = await db.TransactionParticipants.Select(x => x.Id).ToArrayAsync();
        var edit = await ReviewModel(id);
        var itemId = edit.Items[0].Id;
        edit.MerchantName = "Renamed restaurant";
        edit.Charges.Add(new() { Label = "Delivery", Amount = 3000, Operation = ChargeOperation.Add });
        edit.RecalculateGrandTotal = true;
        Assert.IsType<RedirectToActionResult>(await Controller().Review(edit));
        db.ChangeTracker.Clear();
        Assert.Equal(oldParticipants.Order(), (await db.TransactionParticipants.Select(x => x.Id).ToArrayAsync()).Order());
        var split = Assert.IsType<SplitTransactionViewModel>(Assert.IsType<ViewResult>(await Controller().Split(id)).Model);
        Assert.Equal(method, split.SplitMethod);
        Assert.True(split.RequiresFoodPickup);
        Assert.Equal(itemId, Assert.Single(split.Items).Id);
        Assert.Equal(3, JsonDocument.Parse(split.ParticipantsJson).RootElement.GetArrayLength());
        Assert.Contains("user:member", split.ParticipantsJson);
        Assert.Contains("guest:", split.ParticipantsJson);
        if (method == SplitMethod.ByItem)
        {
            var groups = JsonDocument.Parse(split.AssignmentsJson).RootElement.GetProperty(itemId.ToString()).GetProperty("groups");
            Assert.Equal(2, groups.GetArrayLength());
            Assert.Equal(2, groups[0].GetProperty("quantity").GetInt32());
            Assert.Equal(2, groups[1].GetProperty("participants").GetArrayLength());
        }
        Assert.Equal(before.SelectedUserId, (await db.FoodPickupAssignments.SingleAsync()).SelectedUserId);
        Assert.IsType<RedirectToActionResult>(await Controller().Split(split));
        db.ChangeTracker.Clear();
        var after = await db.FoodPickupAssignments.SingleAsync();
        Assert.Equal(before.SelectedUserId, after.SelectedUserId);
        Assert.Equal(before.SelectedAt, after.SelectedAt);
        Assert.Equal(strategy, after.Strategy);
        Assert.Equal(1, await db.FoodPickupDrawHistories.CountAsync());
        Assert.Equal(auditCount, await db.FoodPickupPointAudits.CountAsync());
        Assert.Equal(balances.OrderBy(x => x.Key), (await new FoodPickupPointsService(db).GetBalancesAsync()).OrderBy(x => x.Key));
        Assert.Equal(75000m, (await db.TransactionParticipants.ToListAsync()).Sum(x => x.Amount));
        var stats = await new FoodPickupRotationService(db).GetStatisticsAsync(strategy: strategy);
        Assert.Equal(1, stats.Users.Single(x => x.UserId == before.SelectedUserId).PickupCount);
    }

    [Fact]
    public async Task QuantityChangeKeepsGroupsButRequiresCorrectionAndPreservesPostedPickupOnError()
    {
        var id = await Seed();
        var edit = await ReviewModel(id);
        edit.Items[0].Quantity = 4;
        edit.Items[0].TotalPrice = 96000;
        edit.Subtotal = edit.GrandTotal = 96000;
        await Controller().Review(edit); db.ChangeTracker.Clear();
        var split = Assert.IsType<SplitTransactionViewModel>(Assert.IsType<ViewResult>(await Controller().Split(id)).Model);
        split.RequiresFoodPickup = false;
        var controller = Controller();
        Assert.IsType<ViewResult>(await controller.Split(split));
        Assert.False(controller.ModelState.IsValid);
        Assert.False(split.RequiresFoodPickup);
        Assert.Equal(3, JsonDocument.Parse(split.ParticipantsJson).RootElement.GetArrayLength());
        Assert.Single(await db.FoodPickupAssignments.ToListAsync());
        Assert.Equal(1, await db.FoodPickupPointAudits.CountAsync());
    }

    [Fact]
    public async Task RemovedAndAddedLinesKeepRemainingAssignmentsAndRequireOnlyNewLineAssignment()
    {
        var id = await Seed();
        var edit = await ReviewModel(id);
        var removedId = edit.Items[0].Id;
        edit.Items = [new() { Name = "Replacement", Quantity = 1, UnitPrice = 72000, TotalPrice = 72000 }];
        await Controller().Review(edit); db.ChangeTracker.Clear();
        var split = Assert.IsType<SplitTransactionViewModel>(Assert.IsType<ViewResult>(await Controller().Split(id)).Model);
        Assert.DoesNotContain(removedId.ToString(), JsonDocument.Parse(split.AssignmentsJson).RootElement.EnumerateObject().Select(x => x.Name));
        Assert.NotEqual(removedId, Assert.Single(split.Items).Id);
        Assert.Equal(3, JsonDocument.Parse(split.ParticipantsJson).RootElement.GetArrayLength());
        Assert.True(split.RequiresFoodPickup);
        split.AssignmentsJson = JsonSerializer.Serialize(new Dictionary<string, object> { [split.Items[0].Id.ToString()] = new { groups = new[] {
            new { quantity = 1, participants = new[] { "user:owner", "user:member" } } } } });
        Assert.IsType<RedirectToActionResult>(await Controller().Split(split));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ForeignOrDuplicateItemIdsAreRejectedWithoutChangingSavedData(bool duplicate)
    {
        var id = await Seed();
        var edit = await ReviewModel(id);
        if (duplicate) edit.Items.Add(edit.Items[0]);
        else
        {
            var other = new BillTransaction { TransactionNumber = "OTHER", UploadedByUserId = "other", MerchantName = "Other",
                Items = [new() { Name = "Private", Quantity = 1, TotalPrice = 1, UnitPrice = 1 }] };
            db.Transactions.Add(other); await db.SaveChangesAsync();
            edit.Items[0].Id = other.Items[0].Id;
        }
        edit.MerchantName = "Must not persist";
        var controller = Controller();
        Assert.IsType<ViewResult>(await controller.Review(edit));
        Assert.False(controller.ModelState.IsValid);
        db.ChangeTracker.Clear();
        Assert.Equal("Test restaurant", (await db.Transactions.SingleAsync(x => x.Id == id)).MerchantName);
        Assert.Equal(3, await db.TransactionParticipants.CountAsync());
        Assert.Single(await db.FoodPickupAssignments.ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditingIsStillLockedAfterPaymentActivity(bool awaiting)
    {
        var id = await Seed();
        var edit = await ReviewModel(id);
        var participant = await db.TransactionParticipants.FirstAsync();
        participant.PaymentStatus = awaiting ? ParticipantPaymentStatus.AwaitingConfirmation : ParticipantPaymentStatus.Paid;
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Equal("Details", Assert.IsType<RedirectToActionResult>(await Controller().Review(edit)).ActionName);
        Assert.Equal(3, await db.TransactionParticipants.CountAsync());
        Assert.Single(await db.FoodPickupAssignments.ToListAsync());
    }

    [Fact]
    public async Task OtherModeratorCannotEditAndDraftCannotBePaidUntilSplitIsConfirmed()
    {
        var id = await Seed();
        var edit = await ReviewModel(id);
        Assert.IsType<NotFoundResult>(await Controller("other").Review(edit));
        await Controller().Review(edit); db.ChangeTracker.Clear();
        var member = await db.TransactionParticipants.SingleAsync(x => x.AccountLink != null && x.AccountLink.UserId == "member");
        var payments = new PaymentWorkflowService(db);
        Assert.Equal("SplitPendingReview", (await payments.SubmitClaimAsync(member.Id, "member")).MessageKey);
        Assert.Equal("SplitPendingReview", (await payments.MarkPaidAsync(member.Id, "owner", false)).MessageKey);
        Assert.Empty(await db.PaymentHistories.ToListAsync());
        Assert.Empty(await db.PaymentApprovals.ToListAsync());
        var report = await new ReportQueryService(db, users).QueryAsync(Controller().User, null, null, null, null);
        Assert.Equal(0m, report.TotalAmount);
        Assert.Empty(report.Participants);
        var bills = new MyBillsController(db, users, null!, null!, null!, new SplitBillCalculator(), new TestEnvironment())
        { ControllerContext = Controller().ControllerContext };
        var list = Assert.IsType<MyBillsViewModel>(Assert.IsType<ViewResult>(await bills.Index(CancellationToken.None)).Model);
        Assert.Empty(list.Bills);
    }

    [Fact]
    public async Task ExplicitPickupOffRemovesAssignmentAndReversesPointsOnlyOnSplitSave()
    {
        var id = await Seed();
        await Controller().Review(await ReviewModel(id)); db.ChangeTracker.Clear();
        Assert.Single(await db.FoodPickupAssignments.ToListAsync());
        var split = Assert.IsType<SplitTransactionViewModel>(Assert.IsType<ViewResult>(await Controller().Split(id)).Model);
        split.RequiresFoodPickup = false;
        Assert.IsType<RedirectToActionResult>(await Controller().Split(split)); db.ChangeTracker.Clear();
        Assert.Empty(await db.FoodPickupAssignments.ToListAsync());
        Assert.Empty(await db.FoodPickupPointRounds.ToListAsync());
        Assert.All((await new FoodPickupPointsService(db).GetBalancesAsync()).Values, value => Assert.Equal(0, value));
        Assert.Equal(2, await db.FoodPickupPointAudits.CountAsync());
    }

    [Fact]
    public async Task DisabledRotationKeepsExistingWinnerAndPointsAcrossReviewAndSplit()
    {
        var id = await Seed();
        (await db.FoodPickupConfigurations.SingleAsync()).Enabled = false;
        await db.SaveChangesAsync();
        var before = await db.FoodPickupAssignments.AsNoTracking().SingleAsync();
        await Controller().Review(await ReviewModel(id)); db.ChangeTracker.Clear();
        var split = Assert.IsType<SplitTransactionViewModel>(Assert.IsType<ViewResult>(await Controller().Split(id)).Model);
        Assert.True(split.RequiresFoodPickup); Assert.False(split.PickupRotationEnabled);
        await Controller().Split(split); db.ChangeTracker.Clear();
        Assert.Equal(before.SelectedUserId, (await db.FoodPickupAssignments.SingleAsync()).SelectedUserId);
        Assert.Equal(1, await db.FoodPickupPointAudits.CountAsync());
    }

    private async Task<long> Seed(SplitMethod method = SplitMethod.ByItem, FoodPickupSelectionStrategy strategy = FoodPickupSelectionStrategy.Points)
    {
        (await db.FoodPickupConfigurations.SingleAsync()).Strategy = strategy;
        var tx = new BillTransaction { TransactionNumber = "TEST-EDIT", UploadedByUserId = "owner", MerchantName = "Test restaurant",
            TransactionDate = new(2026, 11, 13), GrandTotal = 72000, Subtotal = 72000, Status = TransactionStatus.Draft,
            Items = [new() { Name = "Promo bundle", LineNumber = 1, Quantity = 3, UnitPrice = 24000, TotalPrice = 72000 }] };
        db.Transactions.Add(tx); await db.SaveChangesAsync();
        var split = new SplitTransactionViewModel { TransactionId = tx.Id, SplitMethod = method, RequiresFoodPickup = true,
            ParticipantNames = "owner\nmember\nGuest", ParticipantsJson = """[{"clientKey":"user:owner","userId":"owner","name":"owner"},{"clientKey":"user:member","userId":"member","name":"member"},{"clientKey":"guest:test","name":"Guest"}]""",
            AssignmentsJson = JsonSerializer.Serialize(new Dictionary<string, object> { [tx.Items[0].Id.ToString()] = new { groups = new[] {
                new { quantity = 2, participants = new[] { "user:owner" } },
                new { quantity = 1, participants = new[] { "user:member", "guest:test" } } } } }) };
        Assert.IsType<RedirectToActionResult>(await Controller().Split(split)); db.ChangeTracker.Clear();
        return tx.Id;
    }

    private async Task<ReviewTransactionViewModel> ReviewModel(long id)
        => Assert.IsType<ReviewTransactionViewModel>(Assert.IsType<ViewResult>(await Controller().Review(id)).Model);

    private TransactionsController Controller(string userId = "owner", bool admin = false)
    {
        var context = new DefaultHttpContext { User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim(ClaimTypes.Role, admin ? DatabaseSeeder.AdminRole : DatabaseSeeder.ModeratorRole)], "Test")) };
        return new(db, users, null!, new SplitBillCalculator(), new TestEnvironment(),
            pickupRotationService: new FoodPickupRotationService(db, new FixedRandom()), currencyCatalog: new CurrencyCatalog())
        {
            ControllerContext = new() { HttpContext = context },
            TempData = new TempDataDictionary(context, new EmptyTempData())
        };
    }
    private sealed class FixedRandom : IFoodPickupRandomSource { public double NextUnitInterval() => 0; }
    private sealed class EmptyTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "Splitbill";
        public string EnvironmentName { get; set; } = "Testing";
        public string WebRootPath { get; set; } = "";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
    public void Dispose() { users.Dispose(); db.Dispose(); connection.Dispose(); }
}
