using Microsoft.EntityFrameworkCore;
using Persistence;

namespace BudgetSplitter.App.Services;

public record PayoutRequest(string Bank, string Value, bool Global = false, bool ResetOverrides = false);
public record PayoutDetails(Guid? MemberId, string Bank, string Kind, string Value, bool IsOverride);

public sealed class PayoutService(AppDbContext db)
{

    public async Task<List<PayoutDetails>> Read(Guid user, Guid? group)
    {
        var active = db.GroupMembers.Where(m => m.GroupId == group && m.RemovedAtUtc == null && m.UserId != null);
        var rows = await db.Payouts
            .Where(p => group == null ? p.UserId == user && p.GroupId == null :
                (p.GroupId == null || p.GroupId == group) && active.Any(m => m.UserId == p.UserId))
            .Select(p => new { p.UserId, p.GroupId, p.BankKey, p.Bank.Name, p.Value,
                MemberId = active.Where(m => m.UserId == p.UserId).Select(m => (Guid?)m.Id).FirstOrDefault() })
            .ToListAsync();

        return rows.GroupBy(x => x.UserId).Select(g =>
        {
            var row = g.OrderByDescending(x => x.GroupId.HasValue).First();
            return new PayoutDetails(row.MemberId, row.Name, PayoutInput.Parse(row.Value).Kind, row.Value, row.GroupId.HasValue);
        }).ToList();
    }

    public async Task Save(Guid user, Guid? group, PayoutRequest input)
    {
        if (group.HasValue && !input.Global && input.ResetOverrides)
            throw new FormatException("Сброс всех групп доступен только при общем изменении");
        var scope = input.Global ? null : group;
        var (key, name) = PayoutInput.Normalize(input.Bank);
        var value = PayoutInput.Parse(input.Value).Value;
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "PayoutBanks" ("Key","Name") VALUES ({key},{name})
                ON CONFLICT ("Key") DO NOTHING
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Payouts" ("Id","UserId","GroupId","BankKey","Value")
                VALUES ({Guid.NewGuid()},{user},{scope},{key},{value})
                ON CONFLICT ("UserId","GroupId") DO UPDATE SET
                    "BankKey" = EXCLUDED."BankKey", "Value" = EXCLUDED."Value"
                """);
            if (scope == null && (input.ResetOverrides || group.HasValue))
                await db.Payouts.Where(p => p.UserId == user && p.GroupId != null &&
                    (input.ResetOverrides || p.GroupId == group)).ExecuteDeleteAsync();
            await tx.CommitAsync();
        });
    }

    public Task Clear(Guid user, Guid? group) =>
        db.Payouts.Where(p => p.UserId == user && p.GroupId == group).ExecuteDeleteAsync();
}
