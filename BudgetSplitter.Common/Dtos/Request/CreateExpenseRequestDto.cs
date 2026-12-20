namespace BudgetSplitter.Common.Dtos.Request;

/// <summary>
/// Request DTO для создания или редактирования расхода
/// </summary>
public class CreateExpenseRequestDto
{
    public string Title { get; set; } = null!;
    public string? Description { get; set; }
    public decimal TotalAmount { get; set; }
    public Guid PayerMemberId { get; set; }
    /// <summary>
    /// Explicitly assigned shares, including the payer when they have a share.
    /// The server derives draft status from the difference between this sum and TotalAmount.
    /// </summary>
    public List<ExpenseShareCreateDto> Shares { get; set; } = new();
}
