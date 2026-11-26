using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Splitbill.Data;
using Splitbill.Models;

namespace Splitbill.Tests;

public sealed class AdminSchemaTests
{
    [Fact]
    public async Task SchemaUpdaterCreatesSharePointAndPickupTablesAdditively()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection).Options);

        await db.Database.EnsureCreatedAsync();
        await DatabaseSchemaUpdater.EnsureAsync(db);
        await DatabaseSchemaUpdater.EnsureAsync(db);

        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) tables.Add(reader.GetString(0));

        Assert.Contains("SharePointConfigurations", tables);
        Assert.Contains("SharePointNotificationOutbox", tables);
        Assert.Contains("AdminUserAuditLogs", tables);
        Assert.Contains("AspNetUsers", tables);
        Assert.Contains("FoodPickupConfigurations", tables);
        Assert.Contains("FoodPickupEligibleUsers", tables);
        Assert.Contains("FoodPickupAssignments", tables);
        Assert.Contains("FoodPickupDrawHistories", tables);
        Assert.Contains("MicrosoftIntegrationConfigurations", tables);
        Assert.Contains("MicrosoftLoginConfigurations", tables);
        Assert.Contains("MicrosoftAccountLinkIntents", tables);

        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var columnCommand = connection.CreateCommand();
        columnCommand.CommandText = "PRAGMA table_info(\"Transactions\");";
        await using var columnReader = await columnCommand.ExecuteReaderAsync();
        while (await columnReader.ReadAsync()) columns.Add(columnReader.GetString(1));
        Assert.Contains("NotificationBaseUrl", columns);
        Assert.Contains("RequiresFoodPickup", columns);

        foreach (var (table, expectedColumn) in new[]
                 {
                     ("FoodPickupConfigurations", "Strategy"),
                     ("FoodPickupAssignments", "Strategy"),
                     ("FoodPickupDrawHistories", "Strategy")
                 })
        {
            var pickupColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using var pickupCommand = connection.CreateCommand();
            pickupCommand.CommandText = $"PRAGMA table_info(\"{table}\");";
            await using var pickupReader = await pickupCommand.ExecuteReaderAsync();
            while (await pickupReader.ReadAsync()) pickupColumns.Add(pickupReader.GetString(1));
            Assert.Contains(expectedColumn, pickupColumns);
        }
    }

    [Fact]
    public async Task SchemaUpdaterBackfillsTransactionsWithCurrentPickupAssignment()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();

        var user = new ApplicationUser { Id = "pickup-user", UserName = "pickup-user", DisplayName = "Pickup User" };
        var participant = new TransactionParticipant { Name = "Pickup User", AccountLink = new ParticipantAccountLink { UserId = user.Id } };
        var transaction = new BillTransaction
        {
            TransactionNumber = "TEST-PICKUP-FLAG", MerchantName = "Test", UploadedByUserId = user.Id,
            GrandTotal = 100, Participants = [participant]
        };
        db.Users.Add(user);
        db.Transactions.Add(transaction);
        await db.SaveChangesAsync();
        db.FoodPickupAssignments.Add(new FoodPickupAssignment
        {
            TransactionId = transaction.Id, SelectedUserId = user.Id, SelectedParticipantId = participant.Id,
            SelectedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();

        // EnsureAsync is idempotent and applies the assignment-based backfill.
        await DatabaseSchemaUpdater.EnsureAsync(db);
        db.ChangeTracker.Clear();
        Assert.True(await db.Transactions.Where(x => x.Id == transaction.Id).Select(x => x.RequiresFoodPickup).SingleAsync());
    }

    [Fact]
    public async Task SchemaUpdaterAppliesMemberBalanceSchemaAdditivelyAndBackfillsPaidAmounts()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();

        var paidUser = new ApplicationUser { Id = "paid-user", UserName = "paid-user", DisplayName = "Paid User" };
        var unpaidUser = new ApplicationUser { Id = "unpaid-user", UserName = "unpaid-user", DisplayName = "Unpaid User" };
        var paidParticipant = new TransactionParticipant
        {
            Name = "Paid User",
            Amount = 45_000m,
            PaidAmount = 0m,
            PaymentStatus = ParticipantPaymentStatus.Paid,
            AccountLink = new ParticipantAccountLink { UserId = paidUser.Id }
        };
        var unpaidParticipant = new TransactionParticipant
        {
            Name = "Unpaid User",
            Amount = 30_000m,
            PaidAmount = 0m,
            PaymentStatus = ParticipantPaymentStatus.Unpaid,
            AccountLink = new ParticipantAccountLink { UserId = unpaidUser.Id }
        };
        var tx = new BillTransaction
        {
            TransactionNumber = "LEGACY-001",
            MerchantName = "Warung",
            UploadedByUserId = paidUser.Id,
            GrandTotal = 75_000m,
            Status = TransactionStatus.Partial,
            Participants = [paidParticipant, unpaidParticipant]
        };
        db.Users.AddRange(paidUser, unpaidUser);
        db.Transactions.Add(tx);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        // Simulate a pre-v1.5.0 SQLite schema missing consolidated tables/columns and TransactionParticipants.PaidAmount.
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                PRAGMA foreign_keys = OFF;
                DROP TABLE "ConsolidatedPaymentAllocations";
                DROP TABLE "ConsolidatedPaymentRequests";
                DROP INDEX IF EXISTS "IX_UserNotifications_ConsolidatedPaymentRequestId";
                CREATE TABLE "UserNotifications_Legacy" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_UserNotifications" PRIMARY KEY AUTOINCREMENT,
                    "UserId" TEXT NOT NULL,
                    "TransactionId" INTEGER NULL,
                    "PaymentApprovalId" INTEGER NULL,
                    "Type" INTEGER NOT NULL,
                    "IsRead" INTEGER NOT NULL,
                    "CreatedAt" TEXT NOT NULL,
                    "ParticipantId" INTEGER NULL,
                    FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
                );
                DROP TABLE "UserNotifications";
                ALTER TABLE "UserNotifications_Legacy" RENAME TO "UserNotifications";
                ALTER TABLE "TransactionParticipants" DROP COLUMN "PaidAmount";
                PRAGMA foreign_keys = ON;
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        await DatabaseSchemaUpdater.EnsureAsync(db);
        await DatabaseSchemaUpdater.EnsureAsync(db);
        db.ChangeTracker.Clear();

        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        }
        Assert.Contains("ConsolidatedPaymentRequests", tables);
        Assert.Contains("ConsolidatedPaymentAllocations", tables);

        var participantColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info(\"TransactionParticipants\");";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync()) participantColumns.Add(reader.GetString(1));
        }
        Assert.Contains("PaidAmount", participantColumns);

        var notifColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info(\"UserNotifications\");";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync()) notifColumns.Add(reader.GetString(1));
        }
        Assert.Contains("ConsolidatedPaymentRequestId", notifColumns);

        var reloadedPaid = await db.TransactionParticipants.AsNoTracking().SingleAsync(x => x.Id == paidParticipant.Id);
        var reloadedUnpaid = await db.TransactionParticipants.AsNoTracking().SingleAsync(x => x.Id == unpaidParticipant.Id);
        Assert.Equal(45_000m, reloadedPaid.PaidAmount);
        Assert.Equal(0m, reloadedUnpaid.PaidAmount);
        Assert.Equal(0, await db.ConsolidatedPaymentRequests.CountAsync());
        Assert.Equal(0, await db.ConsolidatedPaymentAllocations.CountAsync());
    }
}
