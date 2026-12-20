using BudgetSplitter.Common.Authorization;

namespace BudgetSplitter.Common.Dtos.Response;

public class GroupMemberResponseDto
{
    public Guid MemberId { get; set; }
    public string? ExpectedUsername { get; set; }
    public Guid? UserId { get; set; }
    public long? TelegramId { get; set; }
    public string? DisplayName { get; set; }
    public string? Username { get; set; }
    public bool IsOwner { get; set; }
    public GroupRole Role { get; set; }
    public IReadOnlyCollection<GroupPermission> Permissions { get; set; } = Array.Empty<GroupPermission>();
}
