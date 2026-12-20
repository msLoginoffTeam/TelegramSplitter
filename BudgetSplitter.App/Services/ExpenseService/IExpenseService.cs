using BudgetSplitter.Common.Dtos;
using BudgetSplitter.Common.Dtos.Request;
using BudgetSplitter.Common.Dtos.Response;

namespace BudgetSplitter.App.Services.ExpenseService;

public interface IExpenseService
{
    Task<IEnumerable<ExpenseResponseDto>>
        GetGroupExpensesAsync(Guid groupId, bool includeDrafts = true, Guid? payerMemberId = null);

    Task<IEnumerable<MemberExpenseResponseDto>> GetMemberExpensesAsync(
        Guid groupId,
        Guid memberId,
        MemberExpenseInvolvement involvement);

    // детали одной траты (со списком долей)
    Task<ExpenseResponseDto>
        GetExpenseByIdAsync(Guid groupId, Guid expenseId);

    // создаёт черновик или сразу подтверждённую трату
    Task<ExpenseResponseDto>
        CreateExpenseAsync(Guid groupId, CreateExpenseRequestDto dto, Guid createdByUserId);

    // редактирует поля самой траты (metadata)
    Task UpdateExpenseAsync(Guid expenseId, decimal amount);
    Task UpdateExpenseAsync(Guid expenseId, string title);
    Task<ExpenseResponseDto> UpdateExpenseAsync(Guid groupId, Guid expenseId, UpdateExpenseRequestDto dto);

    // удаляет (или помечает удалённой) конкретную трату
    Task DeleteExpenseAsync(Guid groupId, Guid expenseId);

    // подтверждает черновик
    Task ConfirmExpenseAsync(Guid groupId, Guid expenseId);

    Task<IEnumerable<ExpenseShareResponseDto>>
        GetExpenseParticipantsAsync(Guid groupId, Guid expenseId);

    Task AddExpenseParticipantsAsync(
        Guid groupId,
        Guid expenseId,
        ExpenseShareCreateDto share);

    Task UpdateExpenseParticipantAsync(
        Guid groupId,
        Guid expenseId,
        ExpenseShareCreateDto share);

    Task RemoveExpenseParticipantAsync(
        Guid groupId,
        Guid expenseId,
        Guid memberId);

    Task<ExpenseResponseDto> UpdateExpenseShareSettlementAsync(
        Guid groupId,
        Guid expenseId,
        Guid memberId,
        UpdateExpenseShareSettlementRequestDto dto);
}
