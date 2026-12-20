using BudgetSplitter.Common.Dtos;
using BudgetSplitter.Common.Dtos.Response;
using Microsoft.EntityFrameworkCore;
using Persistence;

namespace BudgetSplitter.App.Services.BalanceService;

public class BalanceService : IBalanceService
{
    private readonly AppDbContext _db;
    public BalanceService(AppDbContext db) => _db = db;

    public async Task<BalanceResponseDto> GetBalancesAsync(Guid groupId)
    {
        var creditByCreator = await _db.Expenses
            .Where(e => e.GroupId == groupId && !e.IsDraft)
            .Select(e => new
            {
                Creator = e.PayerMemberId,
                CreditPart = e.TotalAmount - (
                    e.Shares.Where(s => s.MemberId == e.PayerMemberId)
                        .Select(s => (decimal?)s.Amount)
                        .FirstOrDefault() ?? 0m)
            })
            .GroupBy(x => x.Creator)
            .Select(g => new { MemberId = g.Key, Credit = g.Sum(x => x.CreditPart) })
            .ToDictionaryAsync(x => x.MemberId, x => x.Credit);

        var owesByUser = await _db.ExpenseShares
            .Where(es => es.Expense.GroupId == groupId
                         && !es.Expense.IsDraft
                         && es.MemberId != es.Expense.PayerMemberId)
            .GroupBy(es => es.MemberId)
            .Select(g => new { MemberId = g.Key, Owes = g.Sum(es => es.Amount) })
            .ToDictionaryAsync(x => x.MemberId, x => x.Owes);

        var receivedByUser = await _db.Payments
            .Where(p => p.GroupId == groupId)
            .GroupBy(p => p.ToMemberId)
            .Select(g => new { MemberId = g.Key, Received = g.Sum(p => p.Amount) })
            .ToDictionaryAsync(x => x.MemberId, x => x.Received);

        var sentByUser = await _db.Payments
            .Where(p => p.GroupId == groupId)
            .GroupBy(p => p.FromMemberId)
            .Select(g => new { MemberId = g.Key, Sent = g.Sum(p => p.Amount) })
            .ToDictionaryAsync(x => x.MemberId, x => x.Sent);

        var members = await _db.GroupMembers.AsNoTracking()
            .Where(m => m.GroupId == groupId)
            .OrderBy(m => m.UserId).ThenBy(m => m.Id)
            .ToListAsync();

        var result = new BalanceResponseDto();
        foreach (var u in members)
        {
            var credit = creditByCreator.GetValueOrDefault(u.Id, 0m);
            var owes = owesByUser.GetValueOrDefault(u.Id, 0m);
            var received = receivedByUser.GetValueOrDefault(u.Id, 0m);
            var sent = sentByUser.GetValueOrDefault(u.Id, 0m);

            if (u.RemovedAtUtc != null && credit - owes - received + sent == 0) continue;

            result.Balances.Add(new UserBalanceResponseDto
            {
                MemberId = u.Id,
                DisplayName = u.Name,
                Username = u.Username,
                Balance = credit - owes - received + sent
            });
        }

        return result;
    }

    public async Task<TransferSuggestionsResponseDto> GetSuggestedTransfersAsync(Guid groupId, bool useNp)
    {
        var balanceDto = await GetBalancesAsync(groupId);
        var list = balanceDto.Balances
            .Select(b => new
            {
                MemberId = b.MemberId,
                DisplayName = b.DisplayName,
                Username = b.Username,
                Balance = Math.Round(b.Balance, 2)
            })
            .Where(x => x.Balance != 0)
            .ToList();

        var debtors = new Queue<(Guid user, decimal amount, string? name, string? username)>(
            list.Where(x => x.Balance < 0)
                .Select(x => (x.MemberId, -x.Balance, x.DisplayName, x.Username))); // amount > 0
        var creditors = new Queue<(Guid user, decimal amount, string? name, string? username)>(
            list.Where(x => x.Balance > 0)
                .Select(x => (x.MemberId, x.Balance, x.DisplayName, x.Username))); // amount > 0

        var suggestions = new List<TransferSuggestionDto>();
        
        while (debtors.Any() && creditors.Any())
        {
            var (debtor, oweAmt, debtorName, debtorUsername) = debtors.Dequeue();
            var (creditor, credAmt, creditorName, creditorUsername) = creditors.Dequeue();

            var transfer = Math.Min(oweAmt, credAmt);

            suggestions.Add(new TransferSuggestionDto
            {
                FromMemberId = debtor,
                ToMemberId = creditor,
                Amount = transfer,
                FromDisplayName = debtorName,
                FromUsername = debtorUsername,
                ToDisplayName = creditorName,
                ToUsername = creditorUsername
            });

            if (oweAmt > transfer)
                debtors.Enqueue((debtor, oweAmt - transfer, debtorName, debtorUsername));
            if (credAmt > transfer)
                creditors.Enqueue((creditor, credAmt - transfer, creditorName, creditorUsername));
        }

        return new TransferSuggestionsResponseDto
        {
            Transfers = suggestions
        };
    }
    
    public Task<IEnumerable<OperationHistoryResponseDto>> GetHistoryAsync(Guid groupId)
    {
        throw new NotImplementedException();
    }
    //
    // public async Task<IEnumerable<OperationHistoryResponseDto>> GetHistoryAsync(Guid groupId)
    // {
    //     // объединить расходы и платежи в один список, отсортировать по Timestamp
    //     var expenses = await _db.Expenses
    //         .Where(e => e.GroupId == groupId && !e.IsDraft)
    //         .Select(e => new OperationHistoryResponseDto {
    //             Id = e.Id,
    //             Type = "Expense",
    //             InitiatorUserId = e.CreatedById,
    //             Timestamp = e.CreatedAt,
    //             Description = $"Expense '{e.Title}' {e.TotalAmount}₽"
    //         }).ToListAsync();
    //
    //     var payments = await _db.Payments
    //         .Where(p => p.GroupId == groupId)
    //         .Select(p => new OperationHistoryResponseDto {
    //             Id = p.Id,
    //             Type = p.ExpenseId != null ? "PaymentForExpense" : "DirectPayment",
    //             InitiatorUserId = p.FromMemberId,
    //             Timestamp = p.Timestamp,
    //             Description = p.ExpenseId != null
    //                 ? $"Paid {p.Amount}₽ for expense {p.ExpenseId}"
    //                 : $"Transferred {p.Amount}₽ to user {p.ToMemberId}"
    //         }).ToListAsync();
    //
    //     return expenses
    //         .Concat(payments)
    //         .OrderBy(x => x.Timestamp);
    // }
}
