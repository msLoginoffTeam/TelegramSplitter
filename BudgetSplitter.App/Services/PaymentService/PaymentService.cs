using BudgetSplitter.Common.Dtos.Request;
using BudgetSplitter.Common.Dtos.Response;
using BudgetSplitter.Common.Exceptions;
using BudgetSplitter.App.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Persistence;

namespace BudgetSplitter.App.Services.PaymentService;
    public class PaymentService : IPaymentService
    {
        private readonly AppDbContext _db;
        public PaymentService(AppDbContext db) => _db = db;

        public async Task<IEnumerable<PaymentResponseDto>> GetGroupPaymentsAsync(Guid groupId)
        {
            var payments = await _db.Payments
                .Where(p => p.GroupId == groupId)
                .AsNoTracking().Include(payment => payment.FromMember)
                .Include(payment => payment.ToMember)
                .ToListAsync();

            return payments.Select(p => new PaymentResponseDto
            {
                Id = p.Id,
                ExpenseId = p.ExpenseId,
                FromMemberId = p.FromMemberId,
                FromDisplayName = p.FromMember.Name,
                FromUsername = p.FromMember.Username,
                ToMemberId = p.ToMemberId,
                ToDisplayName = p.ToMember.Name,
                ToUsername = p.ToMember.Username,
                CreatedByUserId = p.CreatedByUserId,
                Amount = p.Amount,
                Description = p.Description,
                Timestamp = p.Timestamp
            });
        }

        public async Task<IEnumerable<PaymentResponseDto>> GetUserPaymentsAsync(Guid groupId, Guid memberId)
        {
            var payments = await _db.Payments
                .Where(p => p.GroupId == groupId &&
                            (p.FromMemberId == memberId || p.ToMemberId == memberId))
                .AsNoTracking().Include(payment => payment.FromMember)
                .Include(payment => payment.ToMember)
                .ToListAsync();

            return payments.Select(p => new PaymentResponseDto
            {
                Id = p.Id,
                ExpenseId = p.ExpenseId,
                FromMemberId = p.FromMemberId,
                FromDisplayName = p.FromMember.Name,
                FromUsername = p.FromMember.Username,
                ToMemberId = p.ToMemberId,
                ToDisplayName = p.ToMember.Name,
                ToUsername = p.ToMember.Username,
                CreatedByUserId = p.CreatedByUserId,
                Amount = p.Amount,
                Description = p.Description,
                Timestamp = p.Timestamp
            });
        }

        public async Task<PaymentResponseDto> CreatePaymentForExpenseAsync(
            Guid groupId,
            CreatePaymentForExpenseRequestDto dto,
            Guid createdByUserId)
        {
            EnsurePositiveAmount(dto.Amount);
            var description = NormalizeDescription(dto.Description);

            return await _db.ExecuteInTransactionAsync(async () =>
            {
                await LockExpenseAsync(dto.ExpenseId);

                var expense = await _db.Expenses
                    .Include(e => e.Shares)
                    .FirstOrDefaultAsync(e => e.Id == dto.ExpenseId && e.GroupId == groupId)
                    ?? throw new NotFoundException($"Expense {dto.ExpenseId} not found in group {groupId}");
        
                if (expense.Shares.All(share => share.MemberId != dto.FromMemberId))
                {
                    throw new BadRequestException(
                        $"User {dto.FromMemberId} has no share in expense {dto.ExpenseId}");
                }

                if (dto.FromMemberId == expense.PayerMemberId)
                {
                    throw new BadRequestException("Payer cannot create a payment to themselves.");
                }
        
                await EnsureActiveMembersAsync(groupId, dto.FromMemberId, expense.PayerMemberId);
                var payment = new Payment
                {
                    GroupId = groupId,
                    ExpenseId = expense.Id,
                    FromMemberId = dto.FromMemberId,
                    ToMemberId = expense.PayerMemberId,
                    CreatedByUserId = createdByUserId,
                    Amount = dto.Amount,
                    Description = description,
                    Timestamp = DateTime.UtcNow
                };
                _db.Payments.Add(payment);
                await _db.SaveChangesAsync();
        
                return new PaymentResponseDto
                {
                    Id = payment.Id,
                    ExpenseId = payment.ExpenseId,
                    FromMemberId = payment.FromMemberId,
                    ToMemberId = payment.ToMemberId,
                    CreatedByUserId = payment.CreatedByUserId,
                    Amount = payment.Amount,
                    Description = payment.Description,
                    Timestamp = payment.Timestamp
                };
            });
        }

        private async Task EnsureActiveMembersAsync(Guid groupId, Guid from, Guid to)
        {
            await _db.LockMembershipSnapshotAsync(groupId);
            if (await _db.GroupMembers.CountAsync(m => m.GroupId == groupId && m.RemovedAtUtc == null &&
                                                       (m.Id == from || m.Id == to)) != 2)
                throw new BadRequestException("Both participants must be active group members.");
        }

        public async Task<PaymentResponseDto> CreateDirectPaymentAsync(
            Guid groupId,
            CreateDirectPaymentRequestDto dto,
            Guid createdByUserId)
        {
            EnsurePositiveAmount(dto.Amount);
            var description = NormalizeDescription(dto.Description);
            if (dto.FromMemberId == dto.ToMemberId)
            {
                throw new BadRequestException("Payment sender and recipient must be different users.");
            }

            return await _db.ExecuteInTransactionAsync(async () =>
            {
                await EnsureActiveMembersAsync(groupId, dto.FromMemberId, dto.ToMemberId);

                var payment = new Payment
                {
                    GroupId = groupId,
                    ExpenseId = null,
                    FromMemberId = dto.FromMemberId,
                    ToMemberId = dto.ToMemberId,
                    CreatedByUserId = createdByUserId,
                    Amount = dto.Amount,
                    Description = description,
                    Timestamp = DateTime.UtcNow
                };
                _db.Payments.Add(payment);
                await _db.SaveChangesAsync();

                return new PaymentResponseDto
                {
                    Id = payment.Id,
                    ExpenseId = payment.ExpenseId,
                    FromMemberId = payment.FromMemberId,
                    ToMemberId = payment.ToMemberId,
                    CreatedByUserId = payment.CreatedByUserId,
                    Amount = payment.Amount,
                    Description = payment.Description,
                    Timestamp = payment.Timestamp
                };
            });
        }

         public async Task UpdatePaymentAsync(
             Guid groupId,
             Guid paymentId,
             UpdatePaymentRequestDto dto)
        {
            EnsurePositiveAmount(dto.Amount);
            var description = NormalizeDescription(dto.Description);

             await _db.ExecuteInTransactionAsync(async () =>
             {
                 var payment = await _db.Payments
                     .FirstOrDefaultAsync(p => p.Id == paymentId && p.GroupId == groupId)
                     ?? throw new NotFoundException($"Payment {paymentId} not found");

                 if (payment.ExpenseId is { } expenseId)
                 {
                     await LockExpenseAsync(expenseId);
                     await _db.Entry(payment).ReloadAsync();
                     if (!await _db.ExpenseShares.AnyAsync(
                             share => share.ExpenseId == expenseId && share.MemberId == payment.FromMemberId))
                     {
                         throw new BadRequestException("Share not found");
                     }
        
                 }
        
                payment.Amount = dto.Amount;
                payment.Description = description;
                await _db.SaveChangesAsync();
             });
        }

        public async Task DeletePaymentAsync(Guid groupId, Guid paymentId)
        {
            await _db.ExecuteInTransactionAsync(async () =>
            {
                var payment = await _db.Payments
                    .FirstOrDefaultAsync(p => p.Id == paymentId && p.GroupId == groupId);
                if (payment == null)
                    return;

                if (payment.ExpenseId is { } expenseId)
                {
                    await LockExpenseAsync(expenseId);
                    await _db.Entry(payment).ReloadAsync();
                }

                payment.IsDeleted = true;
                payment.DeletedAtUtc = DateTime.UtcNow;
                payment.DeletedWithExpenseId = null;
                await _db.SaveChangesAsync();
            });
        }

        private static void EnsurePositiveAmount(decimal amount)
        {
            if (amount <= 0)
            {
                throw new BadRequestException("Payment amount must be positive.");
            }
        }

        private static string? NormalizeDescription(string? description)
        {
            var normalized = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
            if (normalized?.Length > 1000)
            {
                throw new BadRequestException("Payment description cannot exceed 1000 characters.");
            }

            return normalized;
        }

        private async Task LockExpenseAsync(Guid expenseId)
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Expenses\" WHERE \"Id\" = {expenseId} AND NOT \"IsDeleted\" FOR UPDATE");
        }
    }
