namespace BudgetSplitter.Common.Dtos.Response;

/// <summary>
/// Compact expense view scoped to one group member.
/// </summary>
public sealed class MemberExpenseResponseDto
{
    public Guid Id { get; init; }
    public string Title { get; init; } = null!;
    public string? Description { get; init; }
    public decimal TotalAmount { get; init; }
    public Guid PayerMemberId { get; init; }
    public string? PayerName { get; init; }
    public string? PayerUsername { get; init; }
    public DateTime CreatedAt { get; init; }
    public bool IsDraft { get; init; }

    public bool IsPayer { get; init; }
    public decimal? ShareAmount { get; init; }
    public decimal? PaidAmount { get; init; }
    public decimal? OverpaymentAmount { get; init; }
    public bool? IsPaid { get; init; }
    public bool? IsPaidByPayments { get; init; }
    public bool? IsManuallySettled { get; init; }
}
