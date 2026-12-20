using System.ComponentModel.DataAnnotations;

namespace BudgetSplitter.Common.Dtos.Request;

public sealed class CreateGroupMemberRequestDto
{
    [Required, MaxLength(200)]
    public string DisplayName { get; set; } = null!;

    [RegularExpression("^@?[a-zA-Z0-9_]{1,32}$")]
    public string? ExpectedUsername { get; set; }
}
