using BudgetSplitter.App.Services.BalanceService;
using Microsoft.EntityFrameworkCore;
using Persistence;

namespace BudgetSplitter.App.Infrastructure.Database;

public static class MemberCutoverCheck
{
    // Only on a disposable restore. Keep one connection for the temporary snapshots.
    public static async Task RehearseAsync(AppDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        if (!db.Database.GetDbConnection().Database.StartsWith("splitter_rehearsal_", StringComparison.Ordinal))
            throw new InvalidOperationException("Rehearsal requires a disposable database.");

        var applied = await db.Database.GetAppliedMigrationsAsync();
        if (applied.LastOrDefault() != "20260811123208_AddSoftDeleteForOperations")
            throw new InvalidOperationException("Unexpected legacy schema; stop before cutover.");

        const string rows = """
            SELECT 'expenses' AS source, to_jsonb(e) - 'PayerMemberId' AS data FROM "Expenses" e
            UNION ALL SELECT 'shares', to_jsonb(s) - 'GroupId' - 'MemberId' FROM "ExpenseShares" s
            UNION ALL SELECT 'payments', to_jsonb(p) - 'FromMemberId' - 'ToMemberId' FROM "Payments" p
            UNION ALL SELECT 'users', to_jsonb(u) FROM "Users" u
            UNION ALL SELECT 'groups', to_jsonb(g) FROM "Groups" g
            UNION ALL SELECT 'memberships', to_jsonb(m) FROM "UserGroups" m
            UNION ALL SELECT 'rights', to_jsonb(r) FROM "GroupMemberPermissions" r
            UNION ALL SELECT 'invites', to_jsonb(i) FROM "GroupInvites" i
            UNION ALL SELECT 'history', to_jsonb(a) FROM "AuditLogEntries" a
            """;
        await db.Database.ExecuteSqlRawAsync("CREATE TEMP TABLE original AS " + rows);
        var expected = await db.Database.SqlQueryRaw<LegacyBalance>("""
            SELECT "GroupId", "UserId", SUM(amount) AS "Balance" FROM (
                SELECT "GroupId", "PayerId" AS "UserId", "TotalAmount" AS amount FROM "Expenses"
                    WHERE NOT "IsDeleted" AND NOT "IsDraft"
                UNION ALL SELECT e."GroupId", s."UserId", -s."Amount" FROM "ExpenseShares" s
                    JOIN "Expenses" e ON s."ExpenseId" = e."Id" WHERE NOT e."IsDeleted" AND NOT e."IsDraft"
                UNION ALL SELECT "GroupId", "FromUserId", "Amount" FROM "Payments" WHERE NOT "IsDeleted"
                UNION ALL SELECT "GroupId", "ToUserId", -"Amount" FROM "Payments" WHERE NOT "IsDeleted"
            ) ledger GROUP BY "GroupId", "UserId"
            """).ToListAsync();

        await db.Database.MigrateAsync();
        await db.Database.ExecuteSqlRawAsync("CREATE TEMP TABLE migrated AS " + rows);
        if (await db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS "Value" FROM (
                (TABLE original EXCEPT ALL TABLE migrated) UNION ALL
                (TABLE migrated EXCEPT ALL TABLE original)
            ) diff
            """).AnyAsync())
            throw new InvalidOperationException("Legacy rows changed during migration.");

        var balances = new BalanceService(db);
        var accounts = await db.GroupMembers.ToDictionaryAsync(m => m.Id, m => m.UserId!.Value);
        var remaining = expected.ToDictionary(b => (b.GroupId, b.UserId), b => b.Balance);
        foreach (var groupId in await db.Groups.Select(g => g.Id).ToListAsync())
        {
            var result = await balances.GetBalancesAsync(groupId);
            foreach (var item in result.Balances)
            {
                remaining.Remove((groupId, accounts[item.MemberId]), out var amount);
                if (item.Balance != amount) throw new InvalidOperationException("Balance mismatch.");
            }
            if (result.Balances.Sum(b => b.Balance) != 0)
                throw new InvalidOperationException("Unbalanced group.");
        }
        if (remaining.Values.Any(v => v != 0)) throw new InvalidOperationException("Missing balances.");
    }

    private sealed record LegacyBalance(Guid GroupId, Guid UserId, decimal Balance);
}
