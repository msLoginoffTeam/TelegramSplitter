using System.Net;
using System.Net.Http.Json;
using BudgetSplitter.App.Authentication;
using BudgetSplitter.App.IntegrationTests.Infrastructure;
using BudgetSplitter.Tests.Shared;
using BudgetSplitter.Common.Authorization;
using Microsoft.EntityFrameworkCore;
using Persistence;
using static BudgetSplitter.App.IntegrationTests.Infrastructure.GroupTestTelegramIds;

namespace BudgetSplitter.App.IntegrationTests.Users;

public sealed class PayoutApiTests(PostgreSqlFixture db) : IntegrationTestBase(db)
{
    private const string Me = "/api/payouts/me";
    private async Task<string> Call(long user, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK, bool delete = false)
    {
        using var request = new HttpRequestMessage(delete ? HttpMethod.Delete : body == null ? HttpMethod.Get : HttpMethod.Put, path);
        request.Headers.Add(TelegramAuthDefaults.InitDataHeaderName, TelegramInitDataBuilder.Create(user));
        if (body != null) request.Content = JsonContent.Create(body);
        using var response = await Client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task ScopeAndPrivacy()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Client.GetAsync(Me)).StatusCode);
        var g = await GroupTestData.SeedGroupAsync(Database);
        await using var context = GroupTestData.CreateDbContext(Database);
        var second = new Group { Title = "Second", OwnerId = g.UserIds[Owner], CreatedById = g.UserIds[Owner] };
        second.Members.Add(new GroupMember { UserId = second.OwnerId, Permissions = { new MemberPermission { Permission = GroupPermission.ViewGroup } } });
        context.Groups.Add(second);
        await context.SaveChangesAsync();
        var a = $"/api/groups/{g.GroupId}/payouts";
        var b = $"/api/groups/{second.Id}/payouts";
        var card = new { bank = "т", value = "4111111111111111" };
        await Call(Member, b, expected: HttpStatusCode.Forbidden);
        await Call(Member, b + "/me", card, HttpStatusCode.Forbidden);
        await Call(Owner, Me, new { bank = "Fake", value = "javascript:x" }, HttpStatusCode.BadRequest);
        await Task.WhenAll(Call(Owner, Me, new { bank = "Мой банк", value = "89991234567" }),
            Call(Member, a + "/me", new { bank = "мой-банк", value = "89991111111" }));
        var banks = await Call(Viewer, "/api/payouts/banks");
        Assert.Equal(3, System.Text.Json.JsonDocument.Parse(banks).RootElement.GetArrayLength());
        Assert.DoesNotContain("8999", banks);
        Assert.Contains("79991234567", await Call(Viewer, a));
        await Call(Owner, a + "/me", card);
        await Call(Owner, b + "/me", card);
        Assert.Equal(2, await context.Database.SqlQueryRaw<int>(
            """SELECT count(*)::int AS "Value" FROM "Payouts" WHERE "Value" = '4111111111111111'""").SingleAsync());
        await Call(Owner, Me, new { bank = "сбер", value = "89992222222" });
        Assert.Contains(card.value, await Call(Viewer, a));
        await Call(Owner, a + "/me", delete: true);
        Assert.Contains("79992222222", await Call(Viewer, a));
        Assert.Contains(card.value, await Call(Owner, b));
        await Call(Owner, a + "/me", card);
        await Call(Owner, a + "/me", new { bank = "т", value = "89994444444", global = true });
        Assert.Contains("79994444444", await Call(Viewer, a));
        Assert.Contains(card.value, await Call(Owner, b));
        await Call(Owner, a + "/me", new { bank = "т", value = "89993333333", global = true, resetOverrides = true });
        Assert.Contains("79993333333", await Call(Owner, b));
        Assert.Contains("79991111111", await Call(Viewer, a));
        await Call(Owner, Me, new { bank = "Т-Банк", value = "89993333333" });
        var entries = await context.AuditLogEntries.ToListAsync();
        Assert.Single(entries, e => e.SubjectType == "PayoutBank" && e.GroupId == null);
        var payouts = entries.Where(e => e.SubjectType == "Payout").ToList();
        Assert.Equal(4, payouts.Count(e => e.GroupId == null && e.ActorTelegramId == Owner));
        Assert.Equal(2, payouts.Count(e => e.GroupId == g.GroupId && e.Operation == "Deleted"));
        Assert.Single(payouts, e => e.GroupId == second.Id && e.Operation == "Deleted");
        Assert.Single(payouts, e => e.GroupId == g.GroupId && e.ActorTelegramId == Member);
        Assert.All(payouts, e =>
        {
            Assert.Null(e.OldValuesJson);
            Assert.Null(e.NewValuesJson);
        });
        var member = await context.GroupMembers.FindAsync(g.MemberIds[Member]);
        member!.RemovedAtUtc = DateTime.UtcNow;
        await context.SaveChangesAsync();
        await Call(Member, a, expected: HttpStatusCode.Forbidden);
        Assert.DoesNotContain("79991111111", await Call(Owner, a));
        await Call(Owner, Me, delete: true);
        Assert.DoesNotContain("79993333333", await Call(Owner, b));
    }

    [Fact]
    public async Task ConcurrentDuplicateSavesWriteOneBankAndOnePayout()
    {
        var g = await GroupTestData.SeedGroupAsync(Database);
        await Call(Owner, Me);
        var input = new { bank = "Банк гонка", value = "89991234567" };
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Call(Owner, Me, input)));
        await using var context = GroupTestData.CreateDbContext(Database);
        Assert.Single(await context.Payouts.Where(p => p.UserId == g.UserIds[Owner]).ToListAsync());
        Assert.Single(await context.AuditLogEntries.Where(e => e.SubjectType == "PayoutBank").ToListAsync());
        Assert.Single(await context.AuditLogEntries.Where(e => e.SubjectType == "Payout").ToListAsync());
    }

    [Fact]
    public async Task RenameIsLocalAndRequiresManageMembersForOthers()
    {
        var g = await GroupTestData.SeedGroupAsync(Database);
        var path = $"/api/groups/{g.GroupId}";
        string Rename(long id) => $"{path}/members/{g.MemberIds[id]}/name";
        var input = new { displayName = "  Саша  " };
        await Call(Viewer, Rename(Viewer), input);
        await Call(Viewer, Rename(Owner), input, HttpStatusCode.Forbidden);
        await Call(NonMember, Rename(Viewer), input, HttpStatusCode.Forbidden);
        await Call(Owner, Rename(Admin), new { displayName = "Друг" });
        await Call(Owner, Rename(Admin), new { displayName = "   " }, HttpStatusCode.BadRequest);
        await Call(Owner, $"{path}/members/{Guid.NewGuid()}/name", input, HttpStatusCode.NotFound);
        var group = await ClientGroup();
        Assert.Equal("Саша", group.Single(m => m.MemberId == g.MemberIds[Viewer]).DisplayName);
        Assert.Equal("Друг", group.Single(m => m.MemberId == g.MemberIds[Admin]).DisplayName);
        await using var context = GroupTestData.CreateDbContext(Database);
        Assert.Equal("Test", (await context.Users.FindAsync(g.UserIds[Viewer]))!.DisplayName);
        Assert.Equal(2, await context.AuditLogEntries.CountAsync(e => e.GroupId == g.GroupId));
        Assert.Contains(await context.AuditLogEntries.ToListAsync(), e =>
            e.SubjectType == "User" && e.GroupId == null && e.ActorTelegramId == Viewer);

        async Task<IEnumerable<BudgetSplitter.Common.Dtos.Response.GroupMemberResponseDto>> ClientGroup() =>
            System.Text.Json.JsonSerializer.Deserialize<BudgetSplitter.Common.Dtos.Response.GroupResponseDto>(
                await Call(Viewer, path), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!.Members;
    }
}
