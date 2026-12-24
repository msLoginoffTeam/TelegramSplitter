using BudgetSplitter.Common.Authorization;

namespace Persistence;

public sealed class GroupMember
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid GroupId { get; set; }
    public Guid? UserId { get; set; }
    public User? User { get; set; }
    public ICollection<MemberPermission> Permissions { get; init; } = new List<MemberPermission>();
    [System.ComponentModel.DataAnnotations.MaxLength(200)]
    public string? Alias { get; set; }
    public string? Name => Alias ?? User?.DisplayName ?? DisplayName;
    public string? Username => User?.Username ?? ExpectedUsername;
    public string Label => Name ?? (Username is null ? User?.TelegramId.ToString() ?? Id.ToString() : $"@{Username}");
    public string? DisplayName { get; set; }
    public string? ExpectedUsername { get; set; }
    public DateTime? CreatedAtUtc { get; set; }
    public DateTime? JoinedAtUtc { get; set; }
    public DateTime? RemovedAtUtc { get; set; }
}

public sealed class MemberPermission
{
    public Guid MemberId { get; set; }
    public GroupPermission Permission { get; set; }
}
