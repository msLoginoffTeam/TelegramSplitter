using BudgetSplitter.Common.Dtos.Request;
using BudgetSplitter.Common.Dtos.Response;
using BudgetSplitter.Common.Exceptions;
using BudgetSplitter.Common.Authorization;
using AuditLogLens.Changes;
using AuditLogLens.Manual;
using AuditLogLens.Pipeline;
using BudgetSplitter.App.Audit;
using BudgetSplitter.App.Authentication;
using BudgetSplitter.App.Infrastructure.Database;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Persistence;
using System.Security.Cryptography;
using System.Text;

namespace BudgetSplitter.App.Services.GroupService;

public partial class GroupService : IGroupService
{
    private readonly AppDbContext _db;
    private readonly TelegramAuthOptions _telegramOptions;
    private readonly TelegramBotIdentityService _botIdentity;
    private readonly IAuditChangeFactory _auditChangeFactory;
    private readonly IAuditPipeline _auditPipeline;

    public GroupService(
        AppDbContext db,
        IOptions<TelegramAuthOptions> telegramOptions,
        TelegramBotIdentityService botIdentity,
        IAuditChangeFactory auditChangeFactory,
        IAuditPipeline auditPipeline)
    {
        _db = db;
        _telegramOptions = telegramOptions.Value;
        _botIdentity = botIdentity;
        _auditChangeFactory = auditChangeFactory;
        _auditPipeline = auditPipeline;
    }

    public async Task<IEnumerable<GroupOverviewResponseDto>> GetMyGroupsAsync(Guid userId)
    {
        var groups = await _db.Groups
            .Where(g => g.Members.Any(ug => ug.UserId == userId && ug.RemovedAtUtc == null))
            .AsNoTracking()
            .ToListAsync();

        return groups
            .Select(g => new GroupOverviewResponseDto
            {
                Id = g.Id,
                Title = g.Title
            });
    }

    public async Task<IEnumerable<GroupOverviewResponseDto>> GetGroupsAsync(long telegramChatId, Guid userId)
    {
        var groups = await _db.Groups
            .Where(g => g.TelegramChatId == telegramChatId && g.Members.Any(ug => ug.UserId == userId && ug.RemovedAtUtc == null))
            .AsNoTracking()
            .ToListAsync();
        
        return groups
            .Select(g => new GroupOverviewResponseDto
            {
                Id = g.Id,
                Title = g.Title
            });
    }

    public async Task<GroupResponseDto> GetGroupAsync(Guid groupId)
    {
        var group = await _db.Groups
            .Include(g => g.Members.Where(m => m.RemovedAtUtc == null))
            .ThenInclude(ug => ug.Permissions)
            .AsNoTracking()
            .FirstOrDefaultAsync(g => g.Id == groupId);

        if (group == null)
            throw new NotFoundException($"Group {groupId} not found");

        return new GroupResponseDto
        {
            Id = group.Id,
            Title = group.Title,
            TelegramChatId = group.TelegramChatId,
            RequiresDeletionConfirmation = await HasFinancialHistoryAsync(groupId),
            Members = group.Members
                .OrderBy(ug => ug.Name)
                .Select(ug => new GroupMemberResponseDto
                {
                    MemberId = ug.Id,
                    ExpectedUsername = ug.ExpectedUsername,
                    UserId = ug.UserId,
                    TelegramId = ug.User?.TelegramId,
                    DisplayName = ug.Name,
                    Username = ug.User?.Username,
                    IsOwner = ug.UserId == group.OwnerId,
                    Role = GroupRolePresets.ResolveRole(
                        ug.Permissions.Select(permission => permission.Permission).ToHashSet(),
                        ug.UserId == group.OwnerId),
                    Permissions = ug.Permissions
                        .Select(permission => permission.Permission)
                        .Order()
                        .ToArray()
                })
                .ToList()
        };
    }

    public async Task<GroupResponseDto> CreateGroupAsync(CreateGroupRequestDto dto, User creator)
    {
        var group = new Group
        {
            Title = dto.Title,
            TelegramChatId = dto.TelegramChatId,
            CreatedById = creator.Id,
            OwnerId = creator.Id
        };
        _db.Groups.Add(group);
        var owner = NewMembership(group.Id, creator);
        ReplacePermissions(owner, GroupRolePresets.All);
        _db.GroupMembers.Add(owner);
        await _db.SaveChangesAsync();
        
        return await GetGroupAsync(group.Id);
    }

    public async Task UpdateGroupAsync(Guid groupId, UpdateGroupRequestDto dto)
    {
        var group = await _db.Groups.FindAsync(groupId);
        if (group == null)
            throw new NotFoundException($"Group {groupId} not found");

        group.Title = dto.Title.Trim();
        await _db.SaveChangesAsync();
    }

    private async Task<bool> HasFinancialHistoryAsync(Guid groupId) =>
        await _db.Groups.IgnoreQueryFilters().AnyAsync(g => g.Id == groupId &&
            (g.Expenses.Any() || g.Payments.Any()));

    public Task DeleteGroupAsync(Guid groupId, Guid actorId, string? confirmationTitle) =>
        _db.ExecuteInTransactionAsync(async () =>
        {
            // Serialize with ownership transfers, renames and new financial operations.
            await LockGroupAsync(groupId);
            var group = await _db.Groups.SingleOrDefaultAsync(g => g.Id == groupId)
                ?? throw new NotFoundException("Group not found.");
            if (group.OwnerId != actorId)
                throw new ForbiddenException("Only the owner can delete a group.");

            if ((confirmationTitle != null || await HasFinancialHistoryAsync(groupId)) &&
                !string.Equals(group.Title, confirmationTitle, StringComparison.Ordinal))
                throw new BadRequestException("Confirm deletion with the current group title.");

            // Member foreign keys restrict deletion. Remove dependent operations first,
            // including hidden rows, then cascade the remaining membership and invite data.
            _db.Payments.RemoveRange(await _db.Payments.IgnoreQueryFilters()
                .Where(p => p.GroupId == groupId).ToListAsync());
            _db.Expenses.RemoveRange(await _db.Expenses.IgnoreQueryFilters()
                .Where(e => e.GroupId == groupId).Include(e => e.Shares).ToListAsync());
            await _db.SaveChangesAsync();
            _db.Payouts.RemoveRange(await _db.Payouts.Where(p => p.GroupId == groupId).ToListAsync());
            _db.Groups.Remove(group);
            await _db.SaveChangesAsync();
        });

    public Task AddUserAsync(Guid groupId, AddGroupUserRequestDto dto) =>
        _db.ExecuteInTransactionAsync(async () =>
        {
            await LockGroupAsync(groupId);
            var group = await _db.Groups.FindAsync(groupId)
                        ?? throw new NotFoundException($"Group {groupId} not found");

            var user = await _db.Users.FirstOrDefaultAsync(u => u.TelegramId == dto.TelegramId);
            if (user == null)
            {
                throw new NotFoundException($"User with telegramId {dto.TelegramId} not found");
            }

            if (!await JoinAsync(group.Id, user))
            {
                throw new BadRequestException($"User with id {dto.TelegramId} already exists in group {groupId}");
            }

            await _db.SaveChangesAsync();
        });

    public Task RemoveUserAsync(Guid groupId, Guid userId) =>
        _db.ExecuteInTransactionAsync(async () =>
        {
            await LockGroupAsync(groupId);
            var isOwner = await _db.Groups
                .AnyAsync(group => group.Id == groupId && group.OwnerId == userId);
            if (isOwner)
            {
                throw new BadRequestException("Transfer ownership before removing the group owner.");
            }

            var ug = await _db.GroupMembers.Include(m => m.Permissions)
                .FirstOrDefaultAsync(x => x.GroupId == groupId && x.UserId == userId && x.RemovedAtUtc == null);
            if (ug != null)
            {
                ug.RemovedAtUtc = DateTime.UtcNow;
                ug.Permissions.Clear();
                await RecordMembershipAsync(ug, added: false);
                await _db.SaveChangesAsync();
            }
            else
            {
                throw new BadRequestException($"User with id {userId} does not exist in group {groupId}");
            }
        });

    public Task UpdateMemberPermissionsAsync(Guid groupId, Guid userId, UpdateGroupMemberPermissionsRequestDto dto) =>
        _db.ExecuteInTransactionAsync(async () =>
        {
            await LockGroupAsync(groupId);
            var group = await _db.Groups.SingleOrDefaultAsync(group => group.Id == groupId)
                        ?? throw new NotFoundException($"Group {groupId} not found");
            if (group.OwnerId == userId)
            {
                throw new BadRequestException("Owner permissions can only change through ownership transfer.");
            }

            var membership = await _db.GroupMembers
                                 .Include(member => member.Permissions)
                                 .SingleOrDefaultAsync(member => member.GroupId == groupId && member.RemovedAtUtc == null && member.UserId == userId)
                             ?? throw new NotFoundException($"User {userId} is not a member of group {groupId}");

            var permissions = ResolvePermissions(dto);
            var previousPermissions = membership.Permissions
                .Select(permission => permission.Permission.ToString())
                .Order()
                .ToArray();
            ReplacePermissions(membership, permissions);

            var role = GroupRolePresets.ResolveRole(permissions, isOwner: false);
            var auditChange = _auditChangeFactory.CreateManual(
                tableName: "GroupMemberPermissions",
                rowKey: new Dictionary<string, object?>
                {
                    [nameof(GroupMember.GroupId)] = groupId,
                    [nameof(GroupMember.UserId)] = userId
                },
                state: AuditChangeState.Modified,
                oldValues: new Dictionary<string, object?>
                {
                    ["Permissions"] = previousPermissions
                },
                newValues: new Dictionary<string, object?>
                {
                    ["MemberUserId"] = userId,
                    ["Role"] = role.ToString(),
                    ["Permissions"] = permissions.Select(permission => permission.ToString()).Order().ToArray()
                },
                extraValues: new Dictionary<string, object?>
                {
                    [AuditMetadataKeys.GroupId] = groupId
                });
            await _auditPipeline.ProcessAsync(_db, [auditChange]);

            await _db.SaveChangesAsync();
        });

    public Task TransferOwnershipAsync(Guid groupId, Guid newOwnerUserId) =>
        _db.ExecuteInTransactionAsync(async () =>
        {
            await LockGroupAsync(groupId);
            var group = await _db.Groups.SingleOrDefaultAsync(group => group.Id == groupId)
                        ?? throw new NotFoundException($"Group {groupId} not found");
            if (group.OwnerId == newOwnerUserId) return;

            var newOwnerMembership = await _db.GroupMembers
                                         .Include(member => member.Permissions)
                                         .SingleOrDefaultAsync(member => member.GroupId == groupId && member.RemovedAtUtc == null && member.UserId == newOwnerUserId)
                                     ?? throw new BadRequestException("New owner must be a group member.");
            var previousOwnerMembership = await _db.GroupMembers
                                             .Include(member => member.Permissions)
                                             .SingleAsync(member => member.GroupId == groupId && member.RemovedAtUtc == null && member.UserId == group.OwnerId);

            ReplacePermissions(previousOwnerMembership, GroupRolePresets.GetPermissions(GroupRole.Admin));
            ReplacePermissions(newOwnerMembership, GroupRolePresets.GetPermissions(GroupRole.Owner));
            group.OwnerId = newOwnerUserId;
            await _db.SaveChangesAsync();
        });

    public async Task<GroupInviteResponseDto> CreateInviteAsync(Guid groupId, Guid createdByUserId)
    {
        var groupExists = await _db.Groups.AnyAsync(group => group.Id == groupId);
        if (!groupExists)
        {
            throw new NotFoundException($"Group {groupId} not found");
        }

        var botUsername = await _botIdentity.GetUsernameAsync();

        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var now = DateTime.UtcNow;
        var expiresAt = now.AddHours(Math.Max(1, _telegramOptions.InviteExpirationHours));

        var invite = new GroupInvite
        {
            GroupId = groupId,
            CreatedByUserId = createdByUserId,
            TokenHash = HashInviteToken(token),
            CreatedAtUtc = now,
            ExpiresAtUtc = expiresAt
        };
        _db.GroupInvites.Add(invite);

        var auditChange = _auditChangeFactory.CreateManual(
            tableName: "GroupInvite",
            rowKey: invite.Id,
            state: AuditChangeState.Added,
            newValues: new Dictionary<string, object?>
            {
                ["TokenSuffix"] = token[^4..],
                [nameof(GroupInvite.ExpiresAtUtc)] = expiresAt
            },
            source: invite,
            extraValues: new Dictionary<string, object?>
            {
                [AuditMetadataKeys.GroupId] = groupId
            });
        await _auditPipeline.ProcessAsync(_db, [auditChange]);
        await _db.SaveChangesAsync();

        return new GroupInviteResponseDto
        {
            InviteUrl = $"https://t.me/{botUsername}?startapp=invite_{token}",
            ExpiresAtUtc = expiresAt
        };
    }

    public async Task<GroupOverviewResponseDto> AcceptInviteAsync(string token, User user, string? signedUsername)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new BadRequestException("Invite token is required.");
        }

        return await _db.ExecuteInTransactionAsync(async () =>
        {
            var invite = await _db.GroupInvites
                .Include(candidate => candidate.Group)
                .SingleOrDefaultAsync(candidate => candidate.TokenHash == HashInviteToken(token));

            if (invite is null)
            {
                throw new BadRequestException("Invite link is invalid or expired.");
            }

            await LockGroupAsync(invite.GroupId);
            await LockInviteAsync(invite.Id);
            await _db.Entry(invite).ReloadAsync();

            if (_db.Entry(invite).State == EntityState.Detached || invite.RevokedAtUtc is not null || invite.ExpiresAtUtc <= DateTime.UtcNow)
            {
                throw new BadRequestException("Invite link is invalid or expired.");
            }

            if (await JoinAsync(invite.GroupId, user, signedUsername))
            {
                await _db.SaveChangesAsync();
            }

            return new GroupOverviewResponseDto
            {
                Id = invite.Group.Id,
                Title = invite.Group.Title
            };
        });
    }

    private static GroupMember NewMembership(Guid groupId, User user) => new()
    {
        GroupId = groupId,
        UserId = user.Id,
        User = user,
        CreatedAtUtc = DateTime.UtcNow,
        JoinedAtUtc = DateTime.UtcNow
    };

    private async Task<bool> JoinAsync(Guid groupId, User user, string? signedUsername = null)
    {
        var member = await _db.GroupMembers.Include(m => m.Permissions)
            .Where(m => m.GroupId == groupId && m.UserId == user.Id)
            .OrderByDescending(m => m.RemovedAtUtc == null)
            .ThenByDescending(m => m.RemovedAtUtc)
            .FirstOrDefaultAsync();
        if (member is { RemovedAtUtc: null }) return false;

        // Never claim a placeholder from a cached profile or a development header.
        string? previousLabel = null;
        if (member is null && !string.IsNullOrWhiteSpace(signedUsername))
        {
            var username = signedUsername.ToLowerInvariant();
            member = await _db.GroupMembers.SingleOrDefaultAsync(m => m.GroupId == groupId &&
                m.UserId == null && m.RemovedAtUtc == null && m.ExpectedUsername == username);
            if (member != null)
            {
                previousLabel = member.Label;
                member.ExpectedUsername = null;
                member.User = user;
                member.UserId = user.Id;
            }
        }

        if (member is null)
        {
            member = NewMembership(groupId, user);
            _db.GroupMembers.Add(member);
        }
        else
        {
            member.RemovedAtUtc = null;
            member.JoinedAtUtc = DateTime.UtcNow;
        }

        ReplacePermissions(member, GroupRolePresets.GetPermissions(GroupRole.Member));
        if (previousLabel != null)
            await RecordLinkAsync(groupId, previousLabel, member.Label, merged: false);
        else
            await RecordMembershipAsync(member, added: true);
        return true;
    }

    private async Task RecordMembershipAsync(GroupMember member, bool added)
    {
        var values = new Dictionary<string, object?> { ["Members"] = new[] { member.Label } };
        var change = _auditChangeFactory.CreateManual(
            tableName: nameof(Group),
            rowKey: member.GroupId,
            state: AuditChangeState.Modified,
            oldValues: added ? null : values,
            newValues: added ? values : null,
            extraValues: new Dictionary<string, object?> { [AuditMetadataKeys.GroupId] = member.GroupId });
        await _auditPipeline.ProcessAsync(_db, [change]);
    }

    private static string HashInviteToken(string token)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private async Task LockInviteAsync(Guid inviteId)
    {
        await _db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"GroupInvites\" WHERE \"Id\" = {inviteId} FOR UPDATE");
    }

    private static IReadOnlySet<GroupPermission> ResolvePermissions(UpdateGroupMemberPermissionsRequestDto dto)
    {
        switch (dto.Role)
        {
            case { } requestedRole when !Enum.IsDefined(requestedRole):
                throw new BadRequestException("The specified group role is invalid.");
            case GroupRole.Owner:
                throw new BadRequestException("Ownership can only change through ownership transfer.");
            case { } role when role != GroupRole.Custom && dto.Permissions is null:
                return GroupRolePresets.GetPermissions(role);
            case null or GroupRole.Custom when dto.Permissions is { Count: > 0 }:
            {
                var permissions = dto.Permissions!.ToHashSet();
                if (permissions.Any(permission => !Enum.IsDefined(permission)))
                {
                    throw new BadRequestException("The custom permission set contains an invalid permission.");
                }

                if (!permissions.Contains(GroupPermission.ViewGroup))
                {
                    throw new BadRequestException("An active group member must retain ViewGroup permission.");
                }

                if (permissions.Contains(GroupPermission.DeleteGroup) || permissions.Contains(GroupPermission.TransferOwnership))
                {
                    throw new BadRequestException("DeleteGroup and TransferOwnership are reserved for the group owner.");
                }

                return permissions;
            }
            default:
                throw new BadRequestException("Specify a non-custom role or a non-empty custom permission set.");
        }
    }

    private static void ReplacePermissions(GroupMember membership, IReadOnlySet<GroupPermission> permissions)
    {
        membership.Permissions.Clear();
        foreach (var permission in permissions)
        {
            membership.Permissions.Add(new MemberPermission
            {
                MemberId = membership.Id,
                Permission = permission
            });
        }
    }
}
