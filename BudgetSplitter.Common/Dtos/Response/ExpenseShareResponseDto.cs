namespace BudgetSplitter.Common.Dtos.Response;

public class ExpenseShareResponseDto
{
    public Guid MemberId { get; set; }
    public string? DisplayName { get; set; }
    public string? Username { get; set; }
    public decimal Amount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal OverpaymentAmount { get; set; }
    public bool IsPaid { get; set; }
    public bool IsPaidByPayments { get; set; }
    public bool IsManuallySettled { get; set; }
}
