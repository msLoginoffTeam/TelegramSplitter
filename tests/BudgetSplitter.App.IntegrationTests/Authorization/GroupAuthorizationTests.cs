using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using BudgetSplitter.App.Authentication;
using BudgetSplitter.App.IntegrationTests.Infrastructure;
using BudgetSplitter.Common.Authorization;
using BudgetSplitter.Common.Dtos.Request;
using BudgetSplitter.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Persistence;

namespace BudgetSplitter.App.IntegrationTests.Authorization;

public sealed class GroupAuthorizationTests(PostgreSqlFixture database) : IntegrationTestBase(database)
{
    [Fact]
    public async Task GroupDetails_NonMemberIsForbidden()
    {
        var data = await SeedGroupAsync();

        using var response = await SendAuthenticatedAsync(HttpMethod.Get, $"/api/groups/{data.GroupId}", TelegramIds.NonMember);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task GroupDetails_ViewerCanRead()
    {
        var data = await SeedGroupAsync();

        using var response = await SendAuthenticatedAsync(HttpMethod.Get, $"/api/groups/{data.GroupId}", TelegramIds.Viewer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task CreateExpense_ViewerIsForbidden()
    {
        var data = await SeedGroupAsync();
        var ownerId = data.MemberIds[TelegramIds.Owner];
        var requestDto = new CreateExpenseRequestDto
        {
            Title = "Dinner",
            TotalAmount = 100,
            PayerMemberId = ownerId
        };

        using var response = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/expenses",
            TelegramIds.Viewer,
            JsonContent.Create(requestDto));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task UpdateExpense_MemberCanUpdateOwnButNotAnotherUsersExpense()
    {
        var data = await SeedGroupAsync();
        var ownExpenseId = await SeedExpenseAsync(data.GroupId, data.MemberIds[TelegramIds.Owner], data.UserIds[TelegramIds.Member]);
        var anotherExpenseId = await SeedExpenseAsync(data.GroupId, data.MemberIds[TelegramIds.Owner], data.UserIds[TelegramIds.Owner]);

        using var ownResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/expenses/{ownExpenseId}/title",
            TelegramIds.Member,
            JsonContent.Create("Updated by author"));
        using var anotherResponse = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/expenses/{anotherExpenseId}/title",
            TelegramIds.Member,
            JsonContent.Create("Attempted update"));

        Assert.Equal(HttpStatusCode.OK, ownResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, anotherResponse.StatusCode);
        await using var db = CreateDbContext();
        Assert.Equal("Updated by author", await db.Expenses.Where(expense => expense.Id == ownExpenseId).Select(expense => expense.Title).SingleAsync());
    }

    [Fact]
    public async Task UpdateExpense_AdminCanUpdateAnotherUsersExpense()
    {
        var data = await SeedGroupAsync();
        var expenseId = await SeedExpenseAsync(data.GroupId, data.MemberIds[TelegramIds.Owner], data.UserIds[TelegramIds.Owner]);

        using var response = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/expenses/{expenseId}/title",
            TelegramIds.Admin,
            JsonContent.Create("Updated by admin"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = CreateDbContext();
        Assert.Equal("Updated by admin", await db.Expenses.Where(expense => expense.Id == expenseId).Select(expense => expense.Title).SingleAsync());
    }

    [Fact]
    public async Task UpdateExpense_WithExpenseFromAnotherGroupReturnsNotFound()
    {
        var firstGroup = await SeedGroupAsync();
        var secondGroup = await SeedGroupAsync(seedOffset: 100);
        var foreignExpenseId = await SeedExpenseAsync(
            secondGroup.GroupId,
            secondGroup.MemberIds[TelegramIds.Owner + 100],
            secondGroup.UserIds[TelegramIds.Owner + 100]);

        using var response = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{firstGroup.GroupId}/expenses/{foreignExpenseId}/title",
            TelegramIds.Member,
            JsonContent.Create("Cross-group mutation"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DeleteGroup_AdminIsForbiddenAndOwnerCanDelete()
    {
        var data = await SeedGroupAsync();

        using var adminResponse = await SendAuthenticatedAsync(HttpMethod.Delete, $"/api/groups/{data.GroupId}", TelegramIds.Admin);
        using var ownerResponse = await SendAuthenticatedAsync(HttpMethod.Delete, $"/api/groups/{data.GroupId}", TelegramIds.Owner);

        Assert.Equal(HttpStatusCode.Forbidden, adminResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ownerResponse.StatusCode);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task DeleteGroup_RequiresExactTitleForHistoryAndPreservesOtherGroups(bool linked, bool hidden)
    {
        var data = await SeedGroupAsync();
        var other = await SeedGroupAsync(100);
        var path = $"/api/groups/{data.GroupId}";
        var owner = data.UserIds[TelegramIds.Owner];
        var payer = data.MemberIds[TelegramIds.Owner];
        var debtor = data.MemberIds[TelegramIds.Member];
        Guid? expenseId = linked ? await GroupTestData.SeedExpenseAsync(Database, data.GroupId,
            payer, owner, [(debtor, 100)]) : null;
        await using var db = CreateDbContext();
        db.Payments.Add(new Payment
        {
            GroupId = data.GroupId, CreatedByUserId = owner, FromMemberId = debtor,
            ToMemberId = payer, ExpenseId = expenseId, Amount = 25, IsDeleted = hidden
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        using var details = await SendAuthenticatedAsync(HttpMethod.Get, path, TelegramIds.Owner);
        var group = await details.Content.ReadFromJsonAsync<BudgetSplitter.Common.Dtos.Response.GroupResponseDto>();
        Assert.True(group!.RequiresDeletionConfirmation);
        using var missing = await SendAuthenticatedAsync(HttpMethod.Delete, path, TelegramIds.Owner);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var wrong = await SendAuthenticatedAsync(HttpMethod.Delete, path, TelegramIds.Owner,
            JsonContent.Create(new { confirmationTitle = group.Title.ToLowerInvariant() }));
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.True(await db.Payments.IgnoreQueryFilters().AnyAsync(p => p.GroupId == data.GroupId));
        using var deleted = await SendAuthenticatedAsync(HttpMethod.Delete, path, TelegramIds.Owner,
            JsonContent.Create(new { confirmationTitle = group.Title }));
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.False(await db.Payments.IgnoreQueryFilters().AnyAsync(p => p.GroupId == data.GroupId));
        Assert.False(await db.Expenses.IgnoreQueryFilters().AnyAsync(e => e.GroupId == data.GroupId));
        Assert.False(await db.ExpenseShares.IgnoreQueryFilters().AnyAsync(s => s.GroupId == data.GroupId));
        Assert.False(await db.GroupMembers.AnyAsync(m => m.GroupId == data.GroupId));
        Assert.Equal(other.GroupId, (await db.Groups.SingleAsync()).Id);
        Assert.Equal(8, await db.Users.CountAsync());
        Assert.True(await db.AuditLogEntries.AnyAsync(e => e.GroupId == data.GroupId &&
            e.SubjectType == "Group" && e.Operation == "Deleted"));
    }

    [Fact]
    public async Task TransferOwnership_ReplacesRoleSetsForPreviousAndNewOwner()
    {
        var data = await SeedGroupAsync();
        var newOwnerId = data.UserIds[TelegramIds.Admin];

        using var response = await SendAuthenticatedAsync(
            HttpMethod.Post,
            $"/api/groups/{data.GroupId}/ownership",
            TelegramIds.Owner,
            JsonContent.Create(new TransferGroupOwnershipRequestDto { NewOwnerUserId = newOwnerId }));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await using var db = CreateDbContext();
        var group = await db.Groups.SingleAsync(group => group.Id == data.GroupId);
        var previousOwnerPermissions = await db.MemberPermissions
            .Where(permission => permission.MemberId == data.MemberIds[TelegramIds.Owner])
            .Select(permission => permission.Permission)
            .ToHashSetAsync();
        var newOwnerPermissions = await db.MemberPermissions
            .Where(permission => permission.MemberId == data.MemberIds[TelegramIds.Admin])
            .Select(permission => permission.Permission)
            .ToHashSetAsync();

        Assert.Equal(newOwnerId, group.OwnerId);
        Assert.True(previousOwnerPermissions.SetEquals(GroupRolePresets.GetPermissions(GroupRole.Admin)));
        Assert.True(newOwnerPermissions.SetEquals(GroupRolePresets.GetPermissions(GroupRole.Owner)));
    }

    [Fact]
    public async Task RemoveUser_CannotRemoveCurrentOwner()
    {
        var data = await SeedGroupAsync();

        using var response = await SendAuthenticatedAsync(
            HttpMethod.Delete,
            $"/api/groups/{data.GroupId}/users/{data.UserIds[TelegramIds.Owner]}",
            TelegramIds.Admin);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task RemoveUser_RemovesMemberFromGroup()
    {
        var data = await SeedGroupAsync();
        var memberId = data.UserIds[TelegramIds.Member];

        using var response = await SendAuthenticatedAsync(
            HttpMethod.Delete,
            $"/api/groups/{data.GroupId}/users/{memberId}",
            TelegramIds.Owner);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = CreateDbContext();
        Assert.False(await db.GroupMembers.AnyAsync(member => member.RemovedAtUtc == null &&
            member.GroupId == data.GroupId && member.UserId == memberId));
        Assert.Empty(await db.MemberPermissions
            .Where(permission => permission.MemberId == data.MemberIds[TelegramIds.Member])
            .ToListAsync());
    }

    [Fact]
    public async Task AcceptInvite_ReaddsRemovedMemberWithDefaultPermissions()
    {
        var data = await SeedGroupAsync();
        var memberId = data.UserIds[TelegramIds.Member];
        const string token = "rejoin-member-invite";

        await using (var db = CreateDbContext())
        {
            db.GroupInvites.Add(new GroupInvite
            {
                GroupId = data.GroupId,
                CreatedByUserId = data.UserIds[TelegramIds.Owner],
                TokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))),
                CreatedAtUtc = DateTime.UtcNow,
                ExpiresAtUtc = DateTime.UtcNow.AddHours(1)
            });
            await db.SaveChangesAsync();
        }

        using (var removeResponse = await SendAuthenticatedAsync(
                   HttpMethod.Delete,
                   $"/api/groups/{data.GroupId}/users/{memberId}",
                   TelegramIds.Owner))
        {
            Assert.Equal(HttpStatusCode.OK, removeResponse.StatusCode);
        }

        using var acceptResponse = await SendAuthenticatedAsync(
            HttpMethod.Post,
            "/api/group-invites/accept",
            TelegramIds.Member,
            JsonContent.Create(new AcceptGroupInviteRequestDto { Token = token }));

        Assert.Equal(HttpStatusCode.OK, acceptResponse.StatusCode);
        await using var verificationDb = CreateDbContext();
        Assert.True(await verificationDb.GroupMembers.AnyAsync(member => member.RemovedAtUtc == null &&
            member.GroupId == data.GroupId && member.UserId == memberId));
        var permissions = await verificationDb.MemberPermissions
            .Where(permission => permission.MemberId == data.MemberIds[TelegramIds.Member])
            .Select(permission => permission.Permission)
            .ToHashSetAsync();
        Assert.True(permissions.SetEquals(GroupRolePresets.GetPermissions(GroupRole.Member)));
    }

    [Fact]
    public async Task UpdateMemberPermissions_CannotGrantOwnerOnlyPermission()
    {
        var data = await SeedGroupAsync();
        var requestDto = new UpdateGroupMemberPermissionsRequestDto
        {
            Role = GroupRole.Custom,
            Permissions = new[]
            {
                GroupPermission.ViewGroup,
                GroupPermission.DeleteGroup
            }
        };

        using var response = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/users/{data.UserIds[TelegramIds.Member]}/permissions",
            TelegramIds.Owner,
            JsonContent.Create(requestDto));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task UpdateMemberPermissions_AppliesPresetRole()
    {
        var data = await SeedGroupAsync();
        var memberId = data.UserIds[TelegramIds.Member];

        using var response = await SendAuthenticatedAsync(
            HttpMethod.Put,
            $"/api/groups/{data.GroupId}/users/{memberId}/permissions",
            TelegramIds.Owner,
            JsonContent.Create(new UpdateGroupMemberPermissionsRequestDto { Role = GroupRole.Viewer }));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await using var db = CreateDbContext();
        var permissions = await db.MemberPermissions
            .Where(permission => permission.MemberId == data.MemberIds[TelegramIds.Member])
            .Select(permission => permission.Permission)
            .ToHashSetAsync();
        Assert.True(permissions.SetEquals(GroupRolePresets.GetPermissions(GroupRole.Viewer)));
    }

    [Fact]
    public async Task PendingMember_RequiresValidInviteAndSignedUsername()
    {
        var data = await SeedGroupAsync();
        var path = $"/api/groups/{data.GroupId}";
        HttpContent Body() => JsonContent.Create(new { displayName = "Anna", expectedUsername = "@Anna_1" });
        using var denied = await SendAuthenticatedAsync(HttpMethod.Post, path + "/members", TelegramIds.Viewer, Body());
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var created = await SendAuthenticatedAsync(HttpMethod.Post, path + "/members", TelegramIds.Owner, Body());
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        using var duplicate = await SendAuthenticatedAsync(HttpMethod.Post, path + "/members", TelegramIds.Owner, Body());
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        await using var db = CreateDbContext();
        var guest = await db.GroupMembers.AsNoTracking().SingleAsync(m => m.ExpectedUsername == "anna_1");
        Assert.Null(guest.UserId);
        await SeedExpenseAsync(data.GroupId, guest.Id, data.UserIds[TelegramIds.Owner]);
        const string token = "shared-invite";
        db.GroupInvites.Add(new GroupInvite
        {
            GroupId = data.GroupId, CreatedByUserId = data.UserIds[TelegramIds.Owner],
            TokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))),
            CreatedAtUtc = DateTime.UtcNow, ExpiresAtUtc = DateTime.UtcNow.AddHours(1)
        });
        await db.SaveChangesAsync();

        async Task<HttpStatusCode> Visit(string? invite, long id, string username)
        {
            using var request = invite == null ? new HttpRequestMessage(HttpMethod.Get, path) :
                new HttpRequestMessage(HttpMethod.Post, "/api/group-invites/accept")
                    { Content = JsonContent.Create(new { token = invite }) };
            request.Headers.Add(TelegramAuthDefaults.InitDataHeaderName,
                TelegramInitDataBuilder.Create(id, username: username));
            using var response = await Client.SendAsync(request);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.Forbidden, await Visit(null, TelegramIds.NonMember, "Anna_1"));
        Assert.Equal(HttpStatusCode.BadRequest, await Visit("wrong", TelegramIds.NonMember, "Anna_1"));
        Assert.Equal(HttpStatusCode.OK, await Visit(token, 55555, "other"));
        Assert.Null((await db.GroupMembers.AsNoTracking().SingleAsync(m => m.Id == guest.Id)).UserId);
        Assert.Equal(HttpStatusCode.OK, await Visit(token, TelegramIds.NonMember, "ANNA_1"));
        Assert.Equal(HttpStatusCode.OK, await Visit(token, TelegramIds.NonMember, "ANNA_1"));
        var linked = await db.GroupMembers.SingleAsync(m => m.User!.TelegramId == TelegramIds.NonMember);
        Assert.Equal(guest.Id, linked.Id);
        var grants = await db.MemberPermissions.Where(p => p.MemberId == linked.Id)
            .Select(p => p.Permission).ToListAsync();
        Assert.DoesNotContain(GroupPermission.UpdateGroup, grants);
        Assert.DoesNotContain(GroupPermission.DeleteGroup, grants);
        Assert.DoesNotContain(GroupPermission.UpdateAnyExpense, grants);
        Assert.DoesNotContain(GroupPermission.ManagePermissions, grants);
        Assert.Null(linked.ExpectedUsername);
        Assert.Equal(linked.Id, (await db.Expenses.SingleAsync()).PayerMemberId);
        Assert.Equal(HttpStatusCode.OK, await Visit(null, TelegramIds.NonMember, "renamed"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Merge_PreservesHistoryAndRights(bool guestHistory, bool accountHistory)
    {
        var data = await SeedGroupAsync();
        var path = $"/api/groups/{data.GroupId}/members";
        using var created = await SendAuthenticatedAsync(HttpMethod.Post, path, TelegramIds.Owner,
            JsonContent.Create(new { displayName = "Guest" }));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        await using var db = CreateDbContext();
        var guestId = await db.GroupMembers.Where(m => m.UserId == null).Select(m => m.Id).SingleAsync();
        var accountId = data.MemberIds[TelegramIds.Viewer];
        var owner = data.UserIds[TelegramIds.Owner];
        if (guestHistory) await SeedExpenseAsync(data.GroupId, guestId, owner);
        if (accountHistory) await SeedExpenseAsync(data.GroupId, accountId, owner);
        var merge = $"{path}/{guestId}/merge/{accountId}";
        using var forbidden = await SendAuthenticatedAsync(HttpMethod.Post, merge, TelegramIds.Viewer);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var response = await SendAuthenticatedAsync(HttpMethod.Post, merge, TelegramIds.Owner);
        var conflict = guestHistory && accountHistory;
        Assert.Equal(conflict ? HttpStatusCode.BadRequest : HttpStatusCode.OK, response.StatusCode);
        var active = await db.GroupMembers.Include(m => m.Permissions).Where(m => m.RemovedAtUtc == null).ToListAsync();
        Assert.Equal(conflict ? 5 : 4, active.Count);
        var viewer = active.Single(m => m.UserId == data.UserIds[TelegramIds.Viewer]);
        Assert.Equal(guestHistory && !conflict ? guestId : accountId, viewer.Id);
        Assert.True(viewer.Permissions.Select(p => p.Permission).ToHashSet().SetEquals(GroupRolePresets.GetPermissions(GroupRole.Viewer)));
        Assert.Equal(conflict ? 2 : 1, await db.Expenses.CountAsync());
        if (!conflict) Assert.Equal(viewer.Id, (await db.Expenses.SingleAsync()).PayerMemberId);
    }

    [Fact]
    public async Task Rename_RequiresUpdateGroupAndNonBlankTitle()
    {
        var data = await SeedGroupAsync();
        var path = $"/api/groups/{data.GroupId}";
        using var denied = await SendAuthenticatedAsync(HttpMethod.Put, path, TelegramIds.Viewer, JsonContent.Create(new { title = "New" }));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var blank = await SendAuthenticatedAsync(HttpMethod.Put, path, TelegramIds.Owner, JsonContent.Create(new { title = " " }));
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        using var saved = await SendAuthenticatedAsync(HttpMethod.Put, path, TelegramIds.Owner, JsonContent.Create(new { title = " New " }));
        Assert.True(saved.IsSuccessStatusCode);
        await using var db = CreateDbContext();
        Assert.Equal("New", (await db.Groups.SingleAsync()).Title);
    }

    private Task<SeededGroup> SeedGroupAsync(long seedOffset = 0) => GroupTestData.SeedGroupAsync(Database, seedOffset);

    private Task<Guid> SeedExpenseAsync(Guid groupId, Guid payerId, Guid createdByUserId)
        => GroupTestData.SeedExpenseAsync(Database, groupId, payerId, createdByUserId);

    private async Task<HttpResponseMessage> SendAuthenticatedAsync(HttpMethod method, string uri, long telegramId, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, uri) { Content = content };
        request.Headers.Add(TelegramAuthDefaults.InitDataHeaderName, TelegramInitDataBuilder.Create(telegramId));
        return await Client.SendAsync(request);
    }

    private AppDbContext CreateDbContext() => GroupTestData.CreateDbContext(Database);

    private static class TelegramIds
    {
        public const long Owner = 100_001;
        public const long Admin = 100_002;
        public const long Member = 100_003;
        public const long Viewer = 100_004;
        public const long NonMember = 100_005;
    }
}
