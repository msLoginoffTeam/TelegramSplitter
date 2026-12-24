using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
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
        await WriteAsync(async () =>
        {
            if (!await db.PayoutBanks.AnyAsync(bank => bank.Key == key))
                db.PayoutBanks.Add(new PayoutBank { Key = key, Name = name });

            var reset = scope == null && (input.ResetOverrides || group.HasValue);
            var rows = await db.Payouts.Where(p => p.UserId == user &&
                (p.GroupId == scope || (reset && (input.ResetOverrides || p.GroupId == group)))).ToListAsync();
            var current = rows.SingleOrDefault(p => p.GroupId == scope);
            if (current == null)
                db.Payouts.Add(new Payout { UserId = user, GroupId = scope, BankKey = key, Value = value });
            else
            {
                current.BankKey = key;
                current.Value = value;
            }
            if (reset) db.Payouts.RemoveRange(rows.Where(p => p.GroupId != null));
        });
    }

    public Task Clear(Guid user, Guid? group) =>
        WriteAsync(async () =>
        {
            var current = await db.Payouts.SingleOrDefaultAsync(p => p.UserId == user && p.GroupId == group);
            if (current != null) db.Payouts.Remove(current);
        });

    private Task WriteAsync(Func<Task> update)
    {
        var attempts = 0;
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // Re-read both scopes on retries; never reuse tracked rows from a rolled-back write.
            while (true)
            {
                if (attempts++ > 0) db.ChangeTracker.Clear();
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
                try
                {
                    await update();
                    await db.SaveChangesAsync();
                    await tx.CommitAsync();
                    return;
                }
                catch (Exception ex) when (attempts < 3 && ex.GetBaseException() is PostgresException
                    {
                        SqlState: PostgresErrorCodes.UniqueViolation,
                        ConstraintName: "PK_PayoutBanks" or "IX_Payouts_UserId_GroupId"
                    })
                {
                    // A concurrent request created the bank or the first payout for this scope.
                    // Serialization failures are handled by the provider's execution strategy.
                }
            }
        });
    }
}
