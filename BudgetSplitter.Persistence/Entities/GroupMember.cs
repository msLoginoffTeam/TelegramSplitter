using BudgetSplitter.Common.Authorization;

namespace Persistence;

public sealed class GroupMember
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid GroupId { get; set; }
    public Guid? UserId { get; set; }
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
