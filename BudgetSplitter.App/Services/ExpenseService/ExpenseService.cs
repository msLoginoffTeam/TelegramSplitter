using Microsoft.EntityFrameworkCore;
using BudgetSplitter.App.Infrastructure.Database;
using BudgetSplitter.Common.Dtos;
using BudgetSplitter.Common.Dtos.Request;
using BudgetSplitter.Common.Dtos.Response;
using BudgetSplitter.Common.Domain;
using BudgetSplitter.Common.Exceptions;
using Persistence;

namespace BudgetSplitter.App.Services.ExpenseService;

public class ExpenseService : IExpenseService
{
    private readonly AppDbContext _db;
    public ExpenseService(AppDbContext db) => _db = db;

    public async Task<IEnumerable<ExpenseResponseDto>> GetGroupExpensesAsync(Guid groupId, bool includeDrafts = true)
    {
        var expenses = await _db.Expenses
            .Where(e => e.GroupId == groupId && (includeDrafts || !e.IsDraft))
            .Include(expense => expense.Payer)
            .Include(expense => expense.Shares).ThenInclude(share => share.User)
            .Include(expense => expense.Payments)
            .AsNoTracking()
            .AsSplitQuery()
            .ToListAsync();

        return expenses.Select(ToResponse);
    }

    public async Task<IEnumerable<MemberExpenseResponseDto>> GetMemberExpensesAsync(
        Guid groupId,
        Guid memberId,
        MemberExpenseInvolvement involvement)
    {
        if (!Enum.IsDefined(involvement))
        {
            throw new BadRequestException("Unknown member expense involvement filter.");
        }

        var isGroupMember = await _db.UserGroups
            .AnyAsync(membership => membership.GroupId == groupId && membership.UserId == memberId);
        if (!isGroupMember)
        {
            throw new NotFoundException($"User {memberId} is not a member of group {groupId}");
        }

        var expenses = _db.Expenses.Where(expense => expense.GroupId == groupId);
        expenses = involvement switch
        {
            MemberExpenseInvolvement.Payer => expenses.Where(expense => expense.PayerId == memberId),
            MemberExpenseInvolvement.Participant => expenses.Where(expense =>
                expense.Shares.Any(share => share.UserId == memberId)),
            _ => expenses.Where(expense =>
                expense.PayerId == memberId || expense.Shares.Any(share => share.UserId == memberId))
        };

        var result = await expenses
            .OrderByDescending(expense => expense.CreatedAt)
            .Include(expense => expense.Payer)
            .Include(expense => expense.Shares.Where(share => share.UserId == memberId))
            .Include(expense => expense.Payments.Where(payment => payment.FromUserId == memberId))
            .AsNoTracking()
            .AsSplitQuery()
            .ToListAsync();

        return result.Select(expense => ToMemberResponse(expense, memberId));
    }

    public async Task<ExpenseResponseDto> GetExpenseByIdAsync(Guid groupId, Guid expenseId)
    {
        var expense = await _db.Expenses
            .Where(x => x.GroupId == groupId && x.Id == expenseId)
            .Include(x => x.Shares).ThenInclude(expenseShare => expenseShare.User)
            .Include(expense => expense.Payer)
            .Include(expense => expense.Payments)
            .AsNoTracking()
            .AsSplitQuery()
            .FirstOrDefaultAsync();
        if (expense == null) throw new NotFoundException($"Expense {expenseId} not found");

        return ToResponse(expense);
    }

    public async Task<ExpenseResponseDto> CreateExpenseAsync(Guid groupId, CreateExpenseRequestDto dto,
        Guid createdByUserId)
    {
        EnsureValidTitle(dto.Title);
        EnsurePositiveAmount(dto.TotalAmount, "Total amount");
        var description = NormalizeDescription(dto.Description);

        var shareUserIds = dto.Shares.Select(share => share.UserId).ToArray();
        if (shareUserIds.Distinct().Count() != shareUserIds.Length)
        {
            throw new BadRequestException("An expense can contain only one share per participant.");
        }

        if (dto.Shares.Any(share => share.Amount <= 0))
        {
            throw new BadRequestException("Each expense participant share must be positive.");
        }

        await EnsureGroupMembersAsync(groupId, shareUserIds.Append(dto.PayerId));

        var sharesTotal = dto.Shares.Sum(share => share.Amount);
        if (sharesTotal > dto.TotalAmount)
        {
            throw new BadRequestException(
                $"Сумма долей ({sharesTotal}) превышает общую сумму {dto.TotalAmount}");
        }

        var expense = new Expense
        {
            GroupId = groupId,
            Title = dto.Title,
            Description = description,
            TotalAmount = dto.TotalAmount,
            PayerId = dto.PayerId,
            CreatedByUserId = createdByUserId,
            CreatedAt = DateTime.UtcNow,
            IsDraft = sharesTotal < dto.TotalAmount
        };
        _db.Expenses.Add(expense);

        foreach (var s in dto.Shares)
        {
            _db.ExpenseShares.Add(new ExpenseShare
            {
                ExpenseId = expense.Id,
                UserId = s.UserId,
                Amount = s.Amount
            });
        }

        await _db.SaveChangesAsync();

        return await GetExpenseByIdAsync(groupId, expense.Id);
    }

    public async Task UpdateExpenseAsync(Guid expenseId, string title)
    {
        EnsureValidTitle(title);

        var expense = await _db.Expenses
            .FirstOrDefaultAsync(e => e.Id == expenseId);
        if (expense == null) throw new NotFoundException($"Expense {expenseId} not found");

        expense.Title = title;

        await _db.SaveChangesAsync();
    }

    public async Task UpdateExpenseAsync(Guid expenseId, decimal totalAmount)
    {
        EnsurePositiveAmount(totalAmount, "Total amount");

        await _db.ExecuteInTransactionAsync(async () =>
        {
            await LockExpenseAsync(expenseId);

            var expense = await _db.Expenses
                .Include(expense => expense.Shares)
                .FirstOrDefaultAsync(e => e.Id == expenseId);
            if (expense == null) throw new NotFoundException($"Expense {expenseId} not found");

            var sharesTotal = expense.Shares.Sum(share => share.Amount);
            if (sharesTotal > totalAmount)
            {
                throw new BadRequestException(
                    $"Сумма долей превышает новую общую сумму {totalAmount}");
            }

            expense.TotalAmount = totalAmount;
            expense.IsDraft = sharesTotal < totalAmount;

            await _db.SaveChangesAsync();
        });
    }

    public async Task<ExpenseResponseDto> UpdateExpenseAsync(
        Guid groupId,
        Guid expenseId,
        UpdateExpenseRequestDto dto)
    {
        EnsureValidTitle(dto.Title);
        EnsurePositiveAmount(dto.TotalAmount, "Total amount");
        var description = NormalizeDescription(dto.Description);

        var shareUserIds = dto.Shares.Select(share => share.UserId).ToArray();
        if (shareUserIds.Distinct().Count() != shareUserIds.Length)
        {
            throw new BadRequestException("An expense can contain only one share per participant.");
        }

        if (dto.Shares.Any(share => share.Amount <= 0))
        {
            throw new BadRequestException("Each expense participant share must be positive.");
        }

        var sharesTotal = dto.Shares.Sum(share => share.Amount);
        if (sharesTotal > dto.TotalAmount)
        {
            throw new BadRequestException(
                $"Сумма долей ({sharesTotal}) превышает общую сумму {dto.TotalAmount}");
        }

        await _db.ExecuteInTransactionAsync(async () =>
        {
            await LockExpenseAsync(expenseId);

            var expense = await _db.Expenses
                .Include(candidate => candidate.Shares)
                .Include(candidate => candidate.Payments)
                .SingleOrDefaultAsync(candidate => candidate.Id == expenseId && candidate.GroupId == groupId);
            if (expense is null)
            {
                throw new NotFoundException($"Expense {expenseId} not found in group {groupId}");
            }

            await EnsureGroupMembersAsync(groupId, shareUserIds.Append(dto.PayerId));

            if (expense.Payments.Count > 0 && expense.PayerId != dto.PayerId)
            {
                throw new BadRequestException("Payer cannot be changed after payments have been recorded for an expense.");
            }

            var sharesByUserId = dto.Shares.ToDictionary(share => share.UserId, share => share.Amount);
            foreach (var paymentsBySender in expense.Payments.GroupBy(payment => payment.FromUserId))
            {
                if (!sharesByUserId.ContainsKey(paymentsBySender.Key))
                {
                    throw new BadRequestException(
                        "Expense participant with recorded payments cannot be removed.");
                }
            }

            expense.Title = dto.Title;
            expense.Description = description;
            expense.TotalAmount = dto.TotalAmount;
            expense.PayerId = dto.PayerId;
            expense.IsDraft = sharesTotal < dto.TotalAmount;

            var targetAmountsByUserId = dto.Shares.ToDictionary(share => share.UserId, share => share.Amount);
            var existingSharesByUserId = expense.Shares.ToDictionary(share => share.UserId);

            foreach (var existingShare in expense.Shares.Where(share => !targetAmountsByUserId.ContainsKey(share.UserId)))
            {
                _db.ExpenseShares.Remove(existingShare);
            }

            foreach (var (userId, amount) in targetAmountsByUserId)
            {
                if (existingSharesByUserId.TryGetValue(userId, out var existingShare))
                {
                    existingShare.Amount = amount;
                    continue;
                }

                _db.ExpenseShares.Add(new ExpenseShare
                {
                    ExpenseId = expense.Id,
                    UserId = userId,
                    Amount = amount
                });
            }

            await _db.SaveChangesAsync();
        });

        return await GetExpenseByIdAsync(groupId, expenseId);
    }

    public async Task DeleteExpenseAsync(Guid groupId, Guid expenseId)
    {
        await _db.ExecuteInTransactionAsync(async () =>
        {
            await LockExpenseAsync(expenseId);
            var expense = await _db.Expenses
                .Include(candidate => candidate.Payments)
                .FirstOrDefaultAsync(e => e.Id == expenseId && e.GroupId == groupId);
            if (expense == null) return;

            var deletedAtUtc = DateTime.UtcNow;
            expense.IsDeleted = true;
            expense.DeletedAtUtc = deletedAtUtc;

            foreach (var payment in expense.Payments)
            {
                payment.IsDeleted = true;
                payment.DeletedAtUtc = deletedAtUtc;
                payment.DeletedWithExpenseId = expense.Id;
            }

            await _db.SaveChangesAsync();
        });
    }

    public async Task ConfirmExpenseAsync(Guid groupId, Guid expenseId)
    {
        var expense = await _db.Expenses
            .Include(candidate => candidate.Shares)
            .FirstOrDefaultAsync(e => e.GroupId == groupId && e.Id == expenseId);
        if (expense == null) throw new NotFoundException($"Expense {expenseId} not found in group {groupId}");
        if (expense.Shares.Sum(share => share.Amount) != expense.TotalAmount)
        {
            throw new BadRequestException("Expense cannot be confirmed until its shares equal the total amount.");
        }
        expense.IsDraft = false;
        await _db.SaveChangesAsync();
    }

    public async Task<IEnumerable<ExpenseShareResponseDto>> GetExpenseParticipantsAsync(Guid groupId, Guid expenseId)
    {
        var expense = await _db.Expenses
            .Where(candidate => candidate.Id == expenseId && candidate.GroupId == groupId)
            .Include(candidate => candidate.Shares).ThenInclude(share => share.User)
            .Include(candidate => candidate.Payer)
            .Include(candidate => candidate.Payments)
            .AsNoTracking()
            .AsSplitQuery()
            .SingleOrDefaultAsync();
        if (expense is null) return [];

        return ToResponse(expense).Shares;
    }

    public async Task AddExpenseParticipantsAsync(Guid groupId, Guid expenseId,
        ExpenseShareCreateDto share)
    {
        EnsurePositiveAmount(share.Amount, "Expense participant share");

        await _db.ExecuteInTransactionAsync(async () =>
        {
            await LockExpenseAsync(expenseId);

            var expense = await _db.Expenses
                          .FirstOrDefaultAsync(candidate => candidate.Id == expenseId && candidate.GroupId == groupId)
                          ?? throw new NotFoundException($"Expense {expenseId} not found in group {groupId}");

            await EnsureGroupMembersAsync(groupId, [share.UserId]);

            var exists = await _db.ExpenseShares
                .AnyAsync(s => s.ExpenseId == expenseId && s.UserId == share.UserId);
            if (exists)
                throw new BadRequestException($"User {share.UserId} is already a participant of expense {expenseId}");

            var sumExisting = await _db.ExpenseShares
                .Where(s => s.ExpenseId == expenseId)
                .SumAsync(s => s.Amount);

            var sharesTotal = sumExisting + share.Amount;
            if (sharesTotal > expense.TotalAmount)
                throw new BadRequestException(
                    $"Сумма долей ({sharesTotal}) превышает общую сумму {expense.TotalAmount}");

            _db.ExpenseShares.Add(new ExpenseShare
            {
                ExpenseId = expenseId,
                UserId = share.UserId,
                Amount = share.Amount
            });

            expense.IsDraft = sharesTotal < expense.TotalAmount;

            await _db.SaveChangesAsync();
        });
    }

    public async Task UpdateExpenseParticipantAsync(Guid groupId, Guid expenseId,
        ExpenseShareCreateDto shareDto)
    {
        EnsurePositiveAmount(shareDto.Amount, "Expense participant share");

        await _db.ExecuteInTransactionAsync(async () =>
        {
            await LockExpenseAsync(expenseId);

            var share = await _db.ExpenseShares
                            .Include(x => x.Expense)
                            .FirstOrDefaultAsync(x => x.ExpenseId == expenseId && x.UserId == shareDto.UserId)
                        ?? throw new NotFoundException($"Share for user {shareDto.UserId} not found");

            if (share.Expense.GroupId != groupId)
                throw new BadRequestException("Wrong group");

            var expense = share.Expense;
            var sumOthers = await _db.ExpenseShares
                .Where(x => x.ExpenseId == expenseId && x.UserId != share.UserId)
                .SumAsync(x => x.Amount);

            var sharesTotal = sumOthers + shareDto.Amount;
            if (sharesTotal > expense.TotalAmount)
                throw new BadRequestException(
                    $"Сумма долей ({sharesTotal}) превышает общую сумму {expense.TotalAmount}");

            share.Amount = shareDto.Amount;
            expense.IsDraft = sharesTotal < expense.TotalAmount;

            await _db.SaveChangesAsync();
        });
    }

    public async Task RemoveExpenseParticipantAsync(Guid groupId, Guid expenseId, Guid userId)
    {
        await _db.ExecuteInTransactionAsync(async () =>
        {
            await LockExpenseAsync(expenseId);
            var share = await _db.ExpenseShares
                .Include(x => x.Expense)
                .FirstOrDefaultAsync(x => x.ExpenseId == expenseId && x.UserId == userId);

            if (share == null)
                return;

            if (share.Expense.GroupId != groupId)
            {
                throw new NotFoundException($"Expense {expenseId} not found in group {groupId}");
            }

            var paidAmount = await _db.Payments
                .Where(payment => payment.ExpenseId == expenseId && payment.FromUserId == userId)
                .SumAsync(payment => payment.Amount);
            if (paidAmount > 0)
            {
                throw new BadRequestException("Participant with recorded payments cannot be removed from an expense.");
            }

            var expense = share.Expense;
            var currentSharesTotal = await _db.ExpenseShares
                .Where(x => x.ExpenseId == expenseId)
                .SumAsync(x => x.Amount);
            var sharesTotal = currentSharesTotal - share.Amount;

            _db.ExpenseShares.Remove(share);
            expense.IsDraft = sharesTotal < expense.TotalAmount;

            await _db.SaveChangesAsync();
        });
    }

    public async Task<ExpenseResponseDto> UpdateExpenseShareSettlementAsync(
        Guid groupId,
        Guid expenseId,
        Guid userId,
        UpdateExpenseShareSettlementRequestDto dto)
    {
        await _db.ExecuteInTransactionAsync(async () =>
        {
            await LockExpenseAsync(expenseId);

            var share = await _db.ExpenseShares
                .Include(candidate => candidate.Expense)
                .FirstOrDefaultAsync(candidate =>
                    candidate.ExpenseId == expenseId && candidate.UserId == userId)
                ?? throw new NotFoundException($"Share for user {userId} not found");

            if (share.Expense.GroupId != groupId)
            {
                throw new NotFoundException($"Expense {expenseId} not found in group {groupId}");
            }

            var paidAmount = await _db.Payments
                .Where(payment => payment.ExpenseId == expenseId && payment.FromUserId == userId)
                .SumAsync(payment => payment.Amount);
            var isPaidByPayments = ExpenseShareSettlement.IsPaidByPayments(
                share.UserId,
                share.Expense.PayerId,
                share.Amount,
                paidAmount);

            if (isPaidByPayments)
            {
                throw new BadRequestException(
                    "A share settled by payments cannot be changed manually.");
            }

            share.IsManuallySettled = dto.IsManuallySettled;
            await _db.SaveChangesAsync();
        });

        return await GetExpenseByIdAsync(groupId, expenseId);
    }

    private async Task EnsureGroupMembersAsync(Guid groupId, IEnumerable<Guid> userIds)
    {
        var requiredUserIds = userIds.Distinct().ToArray();
        var memberCount = await _db.UserGroups
            .CountAsync(membership =>
                membership.GroupId == groupId && requiredUserIds.AsEnumerable().Contains(membership.UserId));

        if (memberCount != requiredUserIds.Length)
        {
            throw new BadRequestException("Payer and expense participants must be members of the group.");
        }
    }

    private static void EnsurePositiveAmount(decimal amount, string fieldName)
    {
        if (amount <= 0)
        {
            throw new BadRequestException($"{fieldName} must be positive.");
        }
    }

    private static void EnsureValidTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new BadRequestException("Expense title is required.");
        }
    }

    private static string? NormalizeDescription(string? description)
    {
        var normalized = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (normalized?.Length > 1000)
        {
            throw new BadRequestException("Expense description cannot exceed 1000 characters.");
        }

        return normalized;
    }

    private static ExpenseResponseDto ToResponse(Expense expense)
    {
        return new ExpenseResponseDto
        {
            Id = expense.Id,
            Title = expense.Title,
            Description = expense.Description,
            TotalAmount = expense.TotalAmount,
            PayerId = expense.PayerId,
            PayerName = expense.Payer.DisplayName,
            PayerUsername = expense.Payer.Username,
            CreatedByUserId = expense.CreatedByUserId,
            CreatedAt = expense.CreatedAt,
            IsDraft = expense.IsDraft,
            Shares = expense.Shares.Select(share =>
            {
                var paidAmount = expense.Payments
                    .Where(payment => payment.FromUserId == share.UserId)
                    .Sum(payment => payment.Amount);
                var isPaidByPayments = ExpenseShareSettlement.IsPaidByPayments(
                    share.UserId,
                    expense.PayerId,
                    share.Amount,
                    paidAmount);

                return new ExpenseShareResponseDto
                {
                    UserId = share.UserId,
                    DisplayName = share.User.DisplayName,
                    Username = share.User.Username,
                    Amount = share.Amount,
                    PaidAmount = paidAmount,
                    OverpaymentAmount = share.UserId == expense.PayerId
                        ? 0m
                        : Math.Max(0m, paidAmount - share.Amount),
                    IsPaid = ExpenseShareSettlement.IsSettled(
                        share.UserId,
                        expense.PayerId,
                        share.Amount,
                        paidAmount,
                        share.IsManuallySettled),
                    IsPaidByPayments = isPaidByPayments,
                    IsManuallySettled = !isPaidByPayments && share.IsManuallySettled
                };
            }).ToList()
        };
    }

    private static MemberExpenseResponseDto ToMemberResponse(Expense expense, Guid memberId)
    {
        var share = expense.Shares.SingleOrDefault();
        var paidAmount = share is null
            ? (decimal?)null
            : expense.Payments.Sum(payment => payment.Amount);
        var isPaidByPayments = share is null
            ? (bool?)null
            : ExpenseShareSettlement.IsPaidByPayments(
                memberId,
                expense.PayerId,
                share.Amount,
                paidAmount!.Value);

        return new MemberExpenseResponseDto
        {
            Id = expense.Id,
            Title = expense.Title,
            Description = expense.Description,
            TotalAmount = expense.TotalAmount,
            PayerId = expense.PayerId,
            PayerName = expense.Payer.DisplayName,
            PayerUsername = expense.Payer.Username,
            CreatedAt = expense.CreatedAt,
            IsDraft = expense.IsDraft,
            IsPayer = expense.PayerId == memberId,
            ShareAmount = share?.Amount,
            PaidAmount = paidAmount,
            OverpaymentAmount = share is null || share.UserId == expense.PayerId
                ? null
                : Math.Max(0m, paidAmount!.Value - share.Amount),
            IsPaid = share is null
                ? null
                : ExpenseShareSettlement.IsSettled(
                    memberId,
                    expense.PayerId,
                    share.Amount,
                    paidAmount!.Value,
                    share.IsManuallySettled),
            IsPaidByPayments = isPaidByPayments,
            IsManuallySettled = share is null
                ? null
                : !isPaidByPayments!.Value && share.IsManuallySettled
        };
    }

    private async Task LockExpenseAsync(Guid expenseId)
    {
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM \"Expenses\" WHERE \"Id\" = {expenseId} AND NOT \"IsDeleted\" FOR UPDATE");
    }
}
