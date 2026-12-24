using System.ComponentModel.DataAnnotations;

namespace BudgetSplitter.Common.Dtos.Request;

public sealed class RenameMemberRequestDto
{
    [Required, MaxLength(200)]
    public string DisplayName { get; set; } = null!;
}
