namespace BudgetSplitter.Common.Dtos.Request;

/// <summary>
/// Request DTO для прямой оплаты между двумя пользователями
/// </summary>
public class CreateDirectPaymentRequestDto
{
    public Guid FromMemberId { get; set; }
    public Guid ToMemberId { get; set; }
    public decimal Amount { get; set; }
    public string? Description { get; set; }
}
