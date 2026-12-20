namespace BudgetSplitter.Common.Dtos;

/// <summary>
/// Response DTO — предложение перевода между участниками
/// </summary>
public class TransferSuggestionDto
{
    public Guid FromMemberId { get; set; }
    public string? FromDisplayName { get; set; }
    public string? FromUsername { get; set; }
    public Guid ToMemberId { get; set; }
    public string? ToDisplayName { get; set; }
    public string? ToUsername { get; set; }
    public decimal Amount { get; set; }
}
