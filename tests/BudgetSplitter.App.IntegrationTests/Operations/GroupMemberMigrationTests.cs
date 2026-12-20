using BudgetSplitter.App.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Persistence;

namespace BudgetSplitter.App.IntegrationTests.Operations;

// A dedicated container keeps legacy schema changes away from the HTTP tests.
public sealed class GroupMemberMigrationTests : IClassFixture<PostgreSqlFixture>
{
    private readonly PostgreSqlFixture _database;

    public GroupMemberMigrationTests(PostgreSqlFixture database) => _database = database;

    [Fact]
    public async Task BackfillPreservesLegacyRowsAndIsolatesFormerMembers()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_database.ConnectionString).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20260811123208_AddSoftDeleteForOperations");
        var owner = Guid.NewGuid();
        var guest = Guid.NewGuid();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var expense = Guid.NewGuid();
        var draft = Guid.NewGuid();
        var payment = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "Users" ("Id","TelegramId") VALUES ({owner},11),({guest},22);
            INSERT INTO "Groups" ("Id","Title","CreatedById","OwnerId")
                VALUES ({a},'A',{owner},{owner}),({b},'B',{owner},{owner});
            INSERT INTO "UserGroups" ("GroupId","UserId") VALUES ({a},{owner}),({a},{guest}),({b},{owner});
            INSERT INTO "GroupMemberPermissions" ("GroupId","UserId","Permission")
                VALUES ({a},{owner},3),({a},{guest},1),({b},{owner},7);
            INSERT INTO "Expenses" ("Id","GroupId","CreatedByUserId","PayerId","Title","TotalAmount","CreatedAt","IsDraft","IsDeleted")
                VALUES ({expense},{a},{owner},{guest},'Dinner',17.23,now(),false,false),
                       ({draft},{b},{owner},{owner},'Taxi',42,now(),true,true);
            INSERT INTO "ExpenseShares" ("Id","ExpenseId","UserId","Amount","IsManuallySettled")
                VALUES (gen_random_uuid(),{expense},{owner},17.23,true),
                       (gen_random_uuid(),{draft},{guest},10,false);
            INSERT INTO "Payments" ("Id","GroupId","CreatedByUserId","FromUserId","ToUserId","Amount","Timestamp","ExpenseId","IsDeleted")
                VALUES ({payment},{b},{owner},{owner},{guest},1.23,now(),{expense},false),
                       (gen_random_uuid(),{b},{owner},{guest},{owner},9,now(),NULL,true);
            """);

        const string target = "20261220101259_BackfillGroupMembers";
        var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(target));
        Assert.Contains("different groups", error.MessageText);
        Assert.DoesNotContain(target, await db.Database.GetAppliedMigrationsAsync());
        await db.Database.ExecuteSqlAsync($"""UPDATE "Payments" SET "GroupId" = {a} WHERE "Id" = {payment} """);
        var before = await ReadLegacyRows(db);
        await migrator.MigrateAsync(target);
        Assert.Equal(before, await ReadLegacyRows(db));
        await migrator.MigrateAsync(target);

        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM "GroupMemberPermissions" WHERE "GroupId" = {a} AND "UserId" = {guest}
            """);
        var drift = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync());
        Assert.Contains("differs from legacy", drift.MessageText);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "GroupMemberPermissions" ("GroupId","UserId","Permission") VALUES ({a},{guest},1)
            """);
        await migrator.MigrateAsync();
        Assert.Equal(before, await ReadLegacyRows(db));
        var members = await db.GroupMembers.ToDictionaryAsync(m => (m.GroupId, m.UserId!.Value));
        Assert.Equal(4, members.Count);
        Assert.Single(members.Values, m => m.RemovedAtUtc != null);
        Assert.NotNull(members[(b, guest)].RemovedAtUtc);
        Assert.All(members.Values, m => Assert.Null(m.JoinedAtUtc));
        var rights = await db.MemberPermissions.ToListAsync();
        Assert.Equal(3, rights.Count);
        foreach (var old in await db.GroupMemberPermissions.ToListAsync())
            Assert.Contains(rights, p => p.MemberId == members[(old.GroupId, old.UserId)].Id &&
                                         p.Permission == old.Permission);

        var expenses = await db.Expenses.IgnoreQueryFilters().ToDictionaryAsync(e => e.Id);
        Assert.Equal(2, expenses.Count);
        Assert.True(expenses[draft].IsDraft && expenses[draft].IsDeleted);
        Assert.Equal(17.23m, expenses[expense].TotalAmount);
        Assert.All(expenses.Values, e =>
        {
            Assert.Equal(owner, e.CreatedByUserId);
            Assert.Equal(members[(e.GroupId, e.PayerId!.Value)].Id, e.PayerMemberId);
        });
        var shares = await db.ExpenseShares.IgnoreQueryFilters().ToListAsync();
        Assert.Equal(2, shares.Count);
        Assert.True(shares.Single(s => s.ExpenseId == expense).IsManuallySettled);
        foreach (var share in shares)
        {
            var group = expenses[share.ExpenseId].GroupId;
            Assert.Equal(group, share.GroupId);
            Assert.Equal(members[(group, share.UserId!.Value)].Id, share.MemberId);
        }
        var payments = await db.Payments.IgnoreQueryFilters().ToListAsync();
        Assert.Equal(2, payments.Count);
        Assert.Equal(1.23m, payments.Single(p => !p.IsDeleted).Amount);
        foreach (var p in payments)
        {
            Assert.Equal(members[(p.GroupId, p.FromUserId!.Value)].Id, p.FromMemberId);
            Assert.Equal(members[(p.GroupId, p.ToUserId!.Value)].Id, p.ToMemberId);
        }
        var wrongMember = members[(b, guest)].Id;
        var rejected = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
            $"""UPDATE "Expenses" SET "PayerMemberId" = {wrongMember} WHERE "Id" = {expense} """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, rejected.SqlState);
    }

    private static Task<List<string>> ReadLegacyRows(AppDbContext db) =>
        db.Database.SqlQueryRaw<string>("""
            SELECT row_data::text AS "Value" FROM (
                SELECT to_jsonb(e) - 'PayerMemberId' AS row_data FROM "Expenses" e
                UNION ALL SELECT to_jsonb(s) - 'GroupId' - 'MemberId' FROM "ExpenseShares" s
                UNION ALL SELECT to_jsonb(p) - 'FromMemberId' - 'ToMemberId' FROM "Payments" p
                UNION ALL SELECT to_jsonb(u) FROM "Users" u
                UNION ALL SELECT to_jsonb(g) FROM "Groups" g
                UNION ALL SELECT to_jsonb(ug) FROM "UserGroups" ug
                UNION ALL SELECT to_jsonb(r) FROM "GroupMemberPermissions" r
            ) source ORDER BY 1
            """).ToListAsync();
}
