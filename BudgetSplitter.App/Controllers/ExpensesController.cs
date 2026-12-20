using BudgetSplitter.App.Authorization;
using BudgetSplitter.App.Services.ExpenseService;
using BudgetSplitter.Common.Dtos;
using BudgetSplitter.Common.Dtos.Request;
using BudgetSplitter.Common.Dtos.Response;
using BudgetSplitter.Common.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BudgetSplitter.App.Controllers
{
    /// <summary>
    /// Controller for managing expenses within a group.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("api/groups/{groupId:guid}/expenses")]
    public class ExpensesController : ControllerBase
    {
        private readonly IExpenseService _expenseService;
        private readonly ICurrentUserService _currentUser;
        private readonly IGroupAuthorizationService _groupAuthorization;

        public ExpensesController(IExpenseService expenseService, ICurrentUserService currentUser, IGroupAuthorizationService groupAuthorization)
        {
            _expenseService = expenseService;
            _currentUser = currentUser;
            _groupAuthorization = groupAuthorization;
        }

        /// <summary>
        /// Retrieves all expenses in the group, including unfinished drafts.
        /// </summary>
        /// <param name="groupId">ID of the group.</param>
        /// <param name="memberId">Optional group member ID to filter expenses by payer.</param>
        /// <returns>List of ExpenseResponseDto.</returns>
        [HttpGet]
        [RequireGroupPermission(GroupPermission.ViewGroup)]
        public async Task<ActionResult<IEnumerable<ExpenseResponseDto>>> GetExpenses(
            Guid groupId,
            [FromQuery] Guid? memberId = null)
        {
            var expenses = await _expenseService.GetGroupExpensesAsync(groupId, payerMemberId: memberId);
            return Ok(expenses);
        }

        // /// <summary>
        // /// Retrieves all draft (unconfirmed) expenses in the group.
        // /// </summary>
        // /// <param name="groupId">ID of the group.</param>
        // /// <returns>List of draft ExpenseResponseDto.</returns>
        // [HttpGet("drafts")]
        // public async Task<ActionResult<IEnumerable<ExpenseResponseDto>>> GetDraftExpenses(Guid groupId)
        // {
        //     throw new NotImplementedException();
        // }

        /// <summary>
        /// Retrieves details for a specific expense.
        /// </summary>
        /// <param name="groupId">ID of the group.</param>
        /// <param name="expenseId">ID of the expense.</param>
        /// <returns>ExpenseResponseDto with full expense details.</returns>
        [HttpGet("{expenseId:guid}")]
        [RequireGroupPermission(GroupPermission.ViewGroup)]
        public async Task<ActionResult<ExpenseResponseDto>> GetExpense(Guid groupId, Guid expenseId)
        {
            var expense = await _expenseService.GetExpenseByIdAsync(groupId, expenseId);
            return Ok(expense);
        }

        /// <summary>
        /// Creates a new expense in the group.
        /// </summary>
        /// <param name="groupId">ID of the group.</param>
        /// <param name="dto">Data for creating the expense.</param>
        /// <returns>The created ExpenseResponseDto.</returns>
        [HttpPost]
        [RequireGroupPermission(GroupPermission.CreateExpense)]
        public async Task<ActionResult<ExpenseResponseDto>> CreateExpense(
            Guid groupId,
            [FromBody] CreateExpenseRequestDto dto)
        {
            var user = await _currentUser.GetRequiredUserAsync();
            var response = await _expenseService.CreateExpenseAsync(groupId, dto, user.Id);
            return Ok(response);
        }

        /// <summary>
        /// Replaces an expense's editable fields and participant shares atomically.
        /// </summary>
        [HttpPut("{expenseId:guid}")]
        public async Task<ActionResult<ExpenseResponseDto>> UpdateExpense(
            Guid groupId,
            Guid expenseId,
            [FromBody] UpdateExpenseRequestDto dto)
        {
            await _groupAuthorization.EnsureExpensePermissionAsync(
                groupId,
                expenseId,
                GroupPermission.UpdateOwnExpense,
                GroupPermission.UpdateAnyExpense);

            var response = await _expenseService.UpdateExpenseAsync(groupId, expenseId, dto);
            return Ok(response);
        }

        /// <summary>
        /// Updates an existing expense’s title
        /// </summary>
        /// <param name="groupId">ID of the group containing the expense.</param>
        /// <param name="expenseId">ID of the expense to update.</param>
        /// <param name="title">New title.</param>
        [HttpPut("{expenseId:guid}/title")]
        public async Task<IActionResult> UpdateExpenseTitle(
            Guid groupId,
            Guid expenseId,
            [FromBody] string title)
        {
            await _groupAuthorization.EnsureExpensePermissionAsync(groupId, expenseId, GroupPermission.UpdateOwnExpense, GroupPermission.UpdateAnyExpense);
            await _expenseService.UpdateExpenseAsync(expenseId, title);
            return Ok();
        }

        /// <summary>
        /// Updates an existing expense’s total amount.
        /// </summary>
        /// <param name="groupId">ID of the group containing the expense.</param>
        /// <param name="expenseId">ID of the expense to update.</param>
        /// <param name="totalAmount">New total amount.</param>
        [HttpPut("{expenseId:guid}/totalAmount")]
        public async Task<IActionResult> UpdateExpenseTotalAmount(
            Guid groupId,
            Guid expenseId,
            [FromBody] decimal totalAmount)
        {
            await _groupAuthorization.EnsureExpensePermissionAsync(groupId, expenseId, GroupPermission.UpdateOwnExpense, GroupPermission.UpdateAnyExpense);
            await _expenseService.UpdateExpenseAsync(expenseId, totalAmount);
            return Ok();
        }

        /// <summary>
        /// Deletes an expense from the group.
        /// </summary>
        /// <param name="groupId">ID of the group.</param>
        /// <param name="expenseId">ID of the expense to delete.</param>
        [HttpDelete("{expenseId:guid}")]
        public async Task<IActionResult> DeleteExpense(Guid groupId, Guid expenseId)
        {
            await _groupAuthorization.EnsureExpensePermissionAsync(groupId, expenseId, GroupPermission.DeleteOwnExpense, GroupPermission.DeleteAnyExpense);
            await _expenseService.DeleteExpenseAsync(groupId, expenseId);
            return Ok();
        }

        /// <summary>
        /// Retrieves all participants and their shares for an expense.
        /// </summary>
        /// <param name="groupId">ID of the group.</param>
        /// <param name="expenseId">ID of the expense.</param>
        /// <returns>List of ExpenseShareResponseDto.</returns>
        [HttpGet("{expenseId:guid}/participants")]
        [RequireGroupPermission(GroupPermission.ViewGroup)]
        public async Task<ActionResult<IEnumerable<ExpenseShareResponseDto>>> GetExpenseParticipants(
            Guid groupId,
            Guid expenseId)
        {
            var shares = await _expenseService.GetExpenseParticipantsAsync(groupId, expenseId);
            return Ok(shares);
        }

        /// <summary>
        /// Adds an explicit participant share to the expense.
        /// </summary>
        /// <param name="groupId">ID of the group.</param>
        /// <param name="expenseId">ID of the expense.</param>
        /// <param name="share">Share details of the new participant.</param>
        [HttpPost("{expenseId:guid}/participants")]
        public async Task<IActionResult> AddExpenseParticipants(
            Guid groupId,
            Guid expenseId,
            [FromBody] ExpenseShareCreateDto share)
        {
            await _groupAuthorization.EnsureExpensePermissionAsync(groupId, expenseId, GroupPermission.UpdateOwnExpense, GroupPermission.UpdateAnyExpense);
            await _expenseService.AddExpenseParticipantsAsync(groupId, expenseId, share);
            return Ok();
        }

        /// <summary>
        /// Updates the share amount for an existing participant in an expense.
        /// </summary>
        /// <param name="groupId">ID of the group.</param>
        /// <param name="expenseId">ID of the expense.</param>
        /// <param name="share">Updated share details for the participant.</param>
        [HttpPut("{expenseId:guid}/participants")]
        public async Task<IActionResult> UpdateExpenseParticipant(
            Guid groupId,
            Guid expenseId,
            [FromBody] ExpenseShareCreateDto share)
        {
            await _groupAuthorization.EnsureExpensePermissionAsync(groupId, expenseId, GroupPermission.UpdateOwnExpense, GroupPermission.UpdateAnyExpense);
            await _expenseService.UpdateExpenseParticipantAsync(groupId, expenseId, share);
            return Ok();
        }

        /// <summary>
        /// Removes a participant share from an expense. The expense may become a draft.
        /// </summary>
        /// <param name="groupId">ID of the group.</param>
        /// <param name="expenseId">ID of the expense.</param>
        /// <param name="memberId">ID of the participant to remove.</param>
        [HttpDelete("{expenseId:guid}/participants/{memberId:guid}")]
        public async Task<IActionResult> RemoveExpenseParticipant(
            Guid groupId,
            Guid expenseId,
            Guid memberId)
        {
            await _groupAuthorization.EnsureExpensePermissionAsync(groupId, expenseId, GroupPermission.UpdateOwnExpense, GroupPermission.UpdateAnyExpense);
            await _expenseService.RemoveExpenseParticipantAsync(groupId, expenseId, memberId);
            return Ok();
        }

        /// <summary>
        /// Marks an unpaid participant share as settled manually, or returns it to unpaid state.
        /// The manual status never changes group balances or suggested transfers.
        /// </summary>
        [HttpPut("{expenseId:guid}/participants/{memberId:guid}/settlement")]
        public async Task<ActionResult<ExpenseResponseDto>> UpdateExpenseShareSettlement(
            Guid groupId,
            Guid expenseId,
            Guid memberId,
            [FromBody] UpdateExpenseShareSettlementRequestDto dto)
        {
            await _groupAuthorization.EnsureExpensePermissionAsync(
                groupId,
                expenseId,
                GroupPermission.UpdateOwnExpense,
                GroupPermission.UpdateAnyExpense);

            var response = await _expenseService.UpdateExpenseShareSettlementAsync(
                groupId,
                expenseId,
                memberId,
                dto);
            return Ok(response);
        }

        // POST api/groups/{groupId}/expenses/{expenseId}/confirm
        // [HttpPost("{expenseId:guid}/confirm")]
        // public async Task<IActionResult> ConfirmExpense(
        //     Guid groupId,
        //     Guid expenseId,
        //     [FromBody] ConfirmExpenseRequestDto dto)
        // {
        //     throw new NotImplementedException();
        // }
    }
}
