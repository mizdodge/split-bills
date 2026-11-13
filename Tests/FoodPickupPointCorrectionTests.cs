using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Splitbill.Controllers;
using Splitbill.Data;
using Splitbill.Models;
using Splitbill.Services;
using Splitbill.ViewModels;

namespace Splitbill.Tests;

public sealed class FoodPickupPointCorrectionTests : IDisposable
{
    private readonly SqliteConnection connection = new("Data Source=:memory:;Foreign Keys=True");
    private readonly ApplicationDbContext db;
    private readonly UserManager<ApplicationUser> users;
    private FoodPickupPointsService Points => new(db);

    public FoodPickupPointCorrectionTests()
    {
        connection.Open(); db = new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        db.Database.EnsureCreated();
        foreach (var role in new[] { "Admin", "Moderator", "Member" })
            db.Roles.Add(new IdentityRole(role) { Id = role, NormalizedName = role.ToUpperInvariant() });
        foreach (var id in new[] { "admin", "b", "c", "moderator", "disabled" })
        {
            db.Users.Add(new() { Id = id, UserName = id, DisplayName = id, LockoutEnd = id == "disabled" ? DateTimeOffset.UtcNow.AddDays(1) : null });
            db.UserRoles.Add(new() { UserId = id, RoleId = id is "admin" or "disabled" ? "Admin" : id == "moderator" ? "Moderator" : "Member" });
            db.FoodPickupEligibleUsers.Add(new() { UserId = id });
        }
        db.FoodPickupConfigurations.Add(new() { Id = 1, Enabled = true, Strategy = FoodPickupSelectionStrategy.Points });
        db.SaveChanges();
        users = new(new UserStore<ApplicationUser>(db), Options.Create(new IdentityOptions()), new PasswordHasher<ApplicationUser>(),
            [], [], new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(), null!, NullLogger<UserManager<ApplicationUser>>.Instance);
    }

    [Fact]
    public async Task CorrectionIsAnAuditedAbsoluteCheckpointAndChangesFuturePriority()
    {
        Assert.True((await Points.SetBalanceAsync("b", 0, 7, "  Restore lost participation  ", "admin")).Succeeded);
        db.ChangeTracker.Clear();
        Assert.Equal(7, (await Points.GetBalancesAsync())["b"]);
        var audit = Assert.Single(await Points.HistoryAsync());
        Assert.Null(audit.TransactionId); Assert.Equal("ManualAdjustment", audit.Kind);
        Assert.Equal("Restore lost participation", audit.Reason); Assert.Equal("admin", audit.ActorName);
        var change = Assert.Single(audit.Snapshot.Changes);
        Assert.Equal(0, change.Before); Assert.Equal(7, change.After); Assert.False(change.IsSelected);
        var preview = await new FoodPickupRotationService(db).PreviewAsync(["admin", "b", "c"]);
        Assert.Equal(1m, preview.Candidates.Single(x => x.UserId == "b").Probability);
        var tx = await Round("AFTER-CORRECTION");
        Assert.Equal("b", tx.PickupAssignment?.SelectedUserId ?? (await db.FoodPickupAssignments.SingleAsync()).SelectedUserId);
        var balance = await Points.GetBalancesAsync();
        Assert.Equal(0, balance["b"]); Assert.Equal(1, balance["c"]);
        // An older correction must not be reapplied as a permanent offset after reset.
        Assert.Single(await db.FoodPickupPointRounds.ToListAsync());
        Assert.DoesNotContain(await Points.HistoryAsync([tx.Id]), x => x.Kind == "ManualAdjustment");
    }

    [Fact]
    public async Task CorrectionsSurviveRemovalOfOlderRoundAndDoNotRedrawSavedWinners()
    {
        var tx = await Round("OLDER");
        var assignment = await db.FoodPickupAssignments.AsNoTracking().SingleAsync();
        var before = (await Points.GetBalancesAsync()).GetValueOrDefault("c");
        await Points.SetBalanceAsync("c", before, 9, "Fix score after incident", "admin");
        Assert.Equal(assignment.SelectedUserId, (await db.FoodPickupAssignments.AsNoTracking().SingleAsync()).SelectedUserId);
        Assert.Equal(assignment.SelectedAt, (await db.FoodPickupAssignments.AsNoTracking().SingleAsync()).SelectedAt);
        await Points.ReconcileAsync(tx, null, "admin", removalKind: "TransactionDeleted");
        db.Transactions.Remove(tx); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Equal(9, (await Points.GetBalancesAsync())["c"]);
        Assert.Contains(await Points.HistoryAsync(), x => x.Kind == "ManualAdjustment" && x.TransactionId == null);
    }

    [Fact]
    public async Task RepeatedSplitAndRerollReplayCorrectionsExactlyOnce()
    {
        await Points.SetBalanceAsync("b", 0, 5, "Restore", "admin");
        var tx = await Round("REROLL");
        var rotation = new FoodPickupRotationService(db, new Fixed());
        await rotation.AssignOrReconcileAsync(tx, "admin"); await db.SaveChangesAsync();
        Assert.Equal(2, await db.FoodPickupPointAudits.CountAsync());
        Assert.Equal(0, (await Points.GetBalancesAsync())["b"]);
        await rotation.RerollAsync(tx, "admin", "Collector unavailable"); await db.SaveChangesAsync();
        var balance = await Points.GetBalancesAsync();
        Assert.Equal(6, balance["b"]);
        Assert.Equal(1, await db.FoodPickupPointAudits.CountAsync(x => x.Kind == "ManualAdjustment"));
        Assert.Equal(1, await db.FoodPickupPointRounds.CountAsync());
    }

    [Fact]
    public async Task StaleAndDuplicatePostsDoNotOverwriteOrAddExtraAudits()
    {
        Assert.True((await Points.SetBalanceAsync("c", 0, 4, "First fix", "admin")).Succeeded);
        Assert.Equal("PointsCorrectionStale", (await Points.SetBalanceAsync("c", 0, 4, "Duplicate POST", "admin")).MessageKey);
        Assert.Equal("PointsCorrectionStale", (await Points.SetBalanceAsync("c", 0, 20, "Stale admin tab", "admin")).MessageKey);
        Assert.Equal("PointsCorrectionNoChange", (await Points.SetBalanceAsync("c", 4, 4, "No change", "admin")).MessageKey);
        Assert.Single(await db.FoodPickupPointAudits.ToListAsync());
        Assert.Equal(4, (await Points.GetBalancesAsync())["c"]);
    }

    [Theory]
    [InlineData("b")]
    [InlineData("moderator")]
    [InlineData("disabled")]
    [InlineData("missing")]
    public async Task OnlyActiveAdminCanCorrectEvenAtServiceBoundary(string actor)
    {
        Assert.Equal("PointsCorrectionDenied", (await Points.SetBalanceAsync("b", 0, 8, "Forged request", actor)).MessageKey);
        Assert.Empty(await db.FoodPickupPointAudits.ToListAsync());
        Assert.Empty(await Points.GetBalancesAsync());
    }

    [Theory]
    [InlineData(-1, "Reason")]
    [InlineData(1000001, "Reason")]
    [InlineData(2, "")]
    [InlineData(2, "   ")]
    [InlineData(2, null)]
    public async Task InvalidScoresOrReasonsCannotWrite(int target, string? reason)
    {
        Assert.False((await Points.SetBalanceAsync("b", 0, target, reason, "admin")).Succeeded);
        Assert.Empty(await db.FoodPickupPointAudits.ToListAsync());
    }

    [Fact]
    public async Task AllowsZeroAndUpperBoundRejectsUnknownTargetAndLongReason()
    {
        Assert.True((await Points.SetBalanceAsync("b", 0, FoodPickupPointsService.MaximumManualBalance, "Boundary", "admin")).Succeeded);
        Assert.True((await Points.SetBalanceAsync("b", FoodPickupPointsService.MaximumManualBalance, 0, "Clear erroneous points", "admin")).Succeeded);
        Assert.Equal(0, (await Points.GetBalancesAsync())["b"]);
        Assert.False((await Points.SetBalanceAsync("b", 0, 1, new string('a', 501), "admin")).Succeeded);
        Assert.False((await Points.SetBalanceAsync("missing", 0, 1, "Unknown account", "admin")).Succeeded);
        Assert.Equal(2, await db.FoodPickupPointAudits.CountAsync());
    }

    [Fact]
    public async Task MethodChangesDoNotEraseCorrectionsOrAlterOtherStrategies()
    {
        await Points.SetBalanceAsync("c", 0, 8, "Restore", "admin");
        (await db.FoodPickupConfigurations.SingleAsync()).Strategy = FoodPickupSelectionStrategy.RoundRobin;
        await db.SaveChangesAsync();
        var stats = await new FoodPickupRotationService(db).GetStatisticsAsync();
        Assert.All(stats.Users, x => Assert.Equal(0, x.PickupCount));
        var preview = await new FoodPickupRotationService(db).PreviewAsync(["b", "c"]);
        Assert.Equal("b", preview.Candidates.Single(x => x.Probability == 1m).UserId);
        Assert.Equal(8, (await Points.GetBalancesAsync())["c"]);
    }

    [Fact]
    public async Task ControllerRejectsBindingErrorsAndRestoresServerOwnedDisplayMetadata()
    {
        var controller = Controller();
        controller.ModelState.AddModelError("NewBalance", "Not a whole number");
        var input = new FoodPickupPointCorrectionViewModel { UserId = "b", NewBalance = 1, ExpectedBalance = 0, Reason = "Test", DisplayName = "Forged" };
        Assert.IsType<ViewResult>(await controller.AdjustPoints(input, CancellationToken.None));
        Assert.Equal("b", input.DisplayName);
        Assert.Empty(await db.FoodPickupPointAudits.ToListAsync());
    }

    [Fact]
    public async Task ControllerUsesAdminPrincipalAndRejectsStaleForm()
    {
        var initial = Assert.IsType<FoodPickupPointCorrectionViewModel>(Assert.IsType<ViewResult>(await Controller().AdjustPoints("b", CancellationToken.None)).Model);
        initial.NewBalance = 3; initial.Reason = "Recovery";
        Assert.IsType<RedirectToActionResult>(await Controller().AdjustPoints(initial, CancellationToken.None));
        initial.NewBalance = 8;
        Assert.IsType<ViewResult>(await Controller().AdjustPoints(initial, CancellationToken.None));
        Assert.Equal(0, initial.ExpectedBalance); Assert.Equal(3, initial.CurrentBalance);
        Assert.Single(await db.FoodPickupPointAudits.ToListAsync());
        Assert.IsType<ForbidResult>(await Controller("b").AdjustPoints(new FoodPickupPointCorrectionViewModel { UserId = "c", ExpectedBalance = 0, NewBalance = 4, Reason = "Unauthorized" }, CancellationToken.None));
    }

    [Fact]
    public void CorrectionEndpointsRequireAdminAndMutationRequiresPostAndCsrf()
    {
        var type = typeof(AdminFoodPickupController);
        Assert.Equal("Admin", type.GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>().Single().Roles);
        var method = type.GetMethods().Single(x => x.Name == "AdjustPoints" && x.GetCustomAttributes(typeof(HttpPostAttribute), false).Length > 0);
        Assert.Single(method.GetCustomAttributes(typeof(ValidateAntiForgeryTokenAttribute), false));
        Assert.Empty(method.GetCustomAttributes(typeof(AllowAnonymousAttribute), false));
    }

    [Fact]
    public async Task MissingTargetsReturnNotFoundWithoutWriting()
    {
        foreach (var id in new[] { "", "  ", "not-an-account", null! })
        {
            Assert.IsType<NotFoundResult>(await Controller().AdjustPoints(id, CancellationToken.None));
            Assert.IsType<NotFoundResult>(await Controller().AdjustPoints(new FoodPickupPointCorrectionViewModel
                { UserId = id, ExpectedBalance = 0, NewBalance = 2, Reason = "Test" }, CancellationToken.None));
        }
        Assert.Empty(await db.FoodPickupPointAudits.ToListAsync());
    }

    private async Task<BillTransaction> Round(string number)
    {
        var tx = new BillTransaction { TransactionNumber = number, MerchantName = "Cafe", UploadedByUserId = "admin", Status = TransactionStatus.Unpaid,
            RequiresFoodPickup = true, Participants = new[] { "admin", "b", "c" }.Select(id => new TransactionParticipant { Name = id, Amount = 1000, AccountLink = new() { UserId = id } }).ToList() };
        db.Transactions.Add(tx); await db.SaveChangesAsync();
        await new FoodPickupRotationService(db, new Fixed()).AssignOrReconcileAsync(tx, "admin"); await db.SaveChangesAsync();
        return tx;
    }
    private AdminFoodPickupController Controller(string id = "admin")
    {
        var context = new DefaultHttpContext { User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, id), new Claim(ClaimTypes.Role, "Admin")], "test")) };
        return new(db, users, null!, new FoodPickupRotationService(db), new TestLocalizer(), Points)
        { ControllerContext = new() { HttpContext = context }, TempData = new TempDataDictionary(context, new TempDataProvider()) };
    }
    private sealed class TempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
    private sealed class TestLocalizer : IStringLocalizer<SharedResource>
    {
        public LocalizedString this[string name] => new(name, name);
        public LocalizedString this[string name, params object[] arguments] => new(name, name);
        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];
    }
    private sealed class Fixed : IFoodPickupRandomSource { public double NextUnitInterval() => 0; }
    public void Dispose() { users.Dispose(); db.Dispose(); connection.Dispose(); }
}
