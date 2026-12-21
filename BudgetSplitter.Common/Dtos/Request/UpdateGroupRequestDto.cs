namespace BudgetSplitter.Common.Dtos.Request;

/// <summary>
/// Request DTO для обновления группы (переименования)
/// </summary>
public class UpdateGroupRequestDto
{
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MaxLength(200)]
    public string Title { get; set; } = null!;
}

public sealed class DeleteGroupRequestDto
{
    public string? ConfirmationTitle { get; set; }
}
