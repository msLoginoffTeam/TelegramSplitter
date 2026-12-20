namespace BudgetSplitter.Common.Dtos.Response;

public class UserBalanceResponseDto
{
    public Guid MemberId { get; set; }
    public decimal Balance { get; set; }
    
    public string? DisplayName { get; set; }
    public string? Username { get; set; }
}
