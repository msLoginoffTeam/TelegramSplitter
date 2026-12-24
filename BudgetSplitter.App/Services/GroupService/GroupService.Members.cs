using AuditLogLens.Changes;
using BudgetSplitter.Common.Authorization;
using BudgetSplitter.App.Audit;
using BudgetSplitter.App.Infrastructure.Database;
using BudgetSplitter.Common.Dtos.Request;
using BudgetSplitter.Common.Exceptions;
using Microsoft.EntityFrameworkCore;
using Persistence;

namespace BudgetSplitter.App.Services.GroupService;

public partial class GroupService
{
    private Task LockGroupAsync(Guid groupId) =>
        _db.Database.ExecuteSqlInterpolatedAsync(
            $"""SELECT 1 FROM "Groups" WHERE "Id" = {groupId} FOR UPDATE""");

    public Task CreateMemberAsync(Guid groupId, CreateGroupMemberRequestDto dto) =>
        _db.ExecuteInTransactionAsync(async () =>
        {
            await LockGroupAsync(groupId);
            var username = string.IsNullOrEmpty(dto.ExpectedUsername)
                ? null : dto.ExpectedUsername.TrimStart('@').ToLowerInvariant();
            if (username != null && await _db.GroupMembers.AnyAsync(m => m.GroupId == groupId &&
                m.RemovedAtUtc == null && (m.ExpectedUsername == username ||
                    (m.User != null && m.User.Username != null && m.User.Username.ToLower() == username))))
                throw new BadRequestException("Username already exists in this group.");

            var member = new GroupMember
            {
                GroupId = groupId,
                DisplayName = dto.DisplayName.Trim(),
                ExpectedUsername = username,
                CreatedAtUtc = DateTime.UtcNow
            };
            _db.GroupMembers.Add(member);
            await RecordMembershipAsync(member, added: true);
            await _db.SaveChangesAsync();
        });

    public Task RenameMemberAsync(Guid groupId, Guid memberId, Guid actorId, string name) =>
        _db.ExecuteInTransactionAsync(async () =>
        {
            await LockGroupAsync(groupId);
            var active = _db.GroupMembers.Where(m => m.GroupId == groupId && m.RemovedAtUtc == null);
            var actor = await active.Include(m => m.Permissions).SingleOrDefaultAsync(m => m.UserId == actorId)
                ?? throw new ForbiddenException("Not a group member.");
            if (actor.Id != memberId && !actor.Permissions.Any(p => p.Permission == GroupPermission.ManageMembers))
                throw new ForbiddenException("Cannot rename another member.");
            var member = await active.SingleOrDefaultAsync(m => m.Id == memberId)
                ?? throw new NotFoundException("Member not found.");
            var before = member.Label;
            if (before == name.Trim()) return;
            member.Alias = name.Trim();
            await RecordMemberChangeAsync(groupId, before, member.Label, "Rename");
            await _db.SaveChangesAsync();
        });

    public Task RemoveGuestAsync(Guid groupId, Guid guestId) =>
        _db.ExecuteInTransactionAsync(async () =>
        {
            await LockGroupAsync(groupId);
            var guest = await GetGuestAsync(groupId, guestId);
            if (await HasOperationsAsync(guestId))
                throw new BadRequestException("Merge this participant instead of removing their financial history.");
            guest.RemovedAtUtc = DateTime.UtcNow;
            await RecordMembershipAsync(guest, added: false);
            await _db.SaveChangesAsync();
        });

    public Task MergeMembersAsync(Guid groupId, Guid guestId, Guid accountMemberId) =>
        _db.ExecuteInTransactionAsync(async () =>
        {
            await LockGroupAsync(groupId);
            var guest = await GetGuestAsync(groupId, guestId);
            var account = await _db.GroupMembers.Include(m => m.Permissions)
                .SingleOrDefaultAsync(m => m.GroupId == groupId && m.Id == accountMemberId &&
                                            m.UserId != null && m.RemovedAtUtc == null)
                ?? throw new BadRequestException("Select an active Telegram account in this group.");

            var previousLabel = guest.Label;
            if (await HasOperationsAsync(guestId))
            {
                if (await HasOperationsAsync(accountMemberId))
                    throw new BadRequestException("Both participants have financial history.");

                // Keep all financial foreign keys unchanged. Release the unique account
                // slot before binding it to the guest inside the same transaction.
                var permissions = account.Permissions.Select(p => p.Permission).ToHashSet();
                account.RemovedAtUtc = DateTime.UtcNow;
                account.Permissions.Clear();
                await _db.SaveChangesAsync();

                guest.UserId = account.UserId;
                guest.User = account.User;
                guest.Alias = account.Alias ?? guest.Alias;
                guest.JoinedAtUtc = account.JoinedAtUtc ?? DateTime.UtcNow;
                guest.ExpectedUsername = null;
                ReplacePermissions(guest, permissions);
            }
            else
            {
                guest.RemovedAtUtc = DateTime.UtcNow;
            }
            await RecordLinkAsync(groupId, previousLabel, account.Label, merged: true);
            await _db.SaveChangesAsync();
        });

    private Task RecordLinkAsync(Guid groupId, string before, string after, bool merged) =>
        RecordMemberChangeAsync(groupId, before, after, merged ? "Merge" : "Link");

    private async Task RecordMemberChangeAsync(Guid groupId, string before, string after, string action)
    {
        var change = _auditChangeFactory.CreateManual(
            tableName: nameof(Group), rowKey: groupId, state: AuditChangeState.Modified,
            oldValues: new Dictionary<string, object?> { ["Members"] = new[] { before } },
            newValues: new Dictionary<string, object?>
            {
                ["Members"] = new[] { after },
                ["MembershipAction"] = action
            },
            extraValues: new Dictionary<string, object?> { [AuditMetadataKeys.GroupId] = groupId });
        await _auditPipeline.ProcessAsync(_db, [change]);
    }

    private async Task<GroupMember> GetGuestAsync(Guid groupId, Guid guestId) =>
        await _db.GroupMembers.SingleOrDefaultAsync(m => m.GroupId == groupId && m.Id == guestId &&
            m.RemovedAtUtc == null && m.UserId == null)
        ?? throw new BadRequestException("Select an active unlinked participant in this group.");

    private async Task<bool> HasOperationsAsync(Guid id) =>
        await _db.Expenses.IgnoreQueryFilters().AnyAsync(e => e.PayerMemberId == id) ||
        await _db.ExpenseShares.IgnoreQueryFilters().AnyAsync(s => s.MemberId == id) ||
        await _db.Payments.IgnoreQueryFilters().AnyAsync(p => p.FromMemberId == id || p.ToMemberId == id);
}
