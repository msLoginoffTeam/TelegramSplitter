using BudgetSplitter.App.Infrastructure.Database;
using BudgetSplitter.App.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Persistence;

namespace BudgetSplitter.App.IntegrationTests.Operations;

public sealed class CutoverRehearsalTests(PostgreSqlFixture database) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public async Task Rehearsal_PreservesLedgerAcrossGroupsAndRestart()
    {
        await using var admin = GroupTestData.CreateDbContext(database);
        await admin.Database.ExecuteSqlRawAsync("CREATE DATABASE splitter_rehearsal_test");
        var cs = new NpgsqlConnectionStringBuilder(database.ConnectionString) { Database = "splitter_rehearsal_test" };
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cs.ConnectionString).Options;
        await using var db = new AppDbContext(options);
        await db.GetService<IMigrator>().MigrateAsync("20260811123208_AddSoftDeleteForOperations");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Users" ("Id","TelegramId","DisplayName")
                SELECT gen_random_uuid(), n, 'Участник ' || n FROM generate_series(1,8) n;
            INSERT INTO "Groups" ("Id","Title","OwnerId","CreatedById")
                SELECT gen_random_uuid(),'Группа ' || n,u."Id",u."Id"
                FROM generate_series(1,5) n, "Users" u WHERE u."TelegramId"=1;
            INSERT INTO "UserGroups" ("GroupId","UserId") SELECT g."Id", u."Id" FROM "Groups" g,"Users" u WHERE u."TelegramId" < 8;
            INSERT INTO "GroupMemberPermissions" ("GroupId","UserId","Permission")
                SELECT "GroupId","UserId",1 FROM "UserGroups";
            INSERT INTO "GroupInvites" ("Id","GroupId","CreatedByUserId","TokenHash","CreatedAtUtc","ExpiresAtUtc")
                SELECT gen_random_uuid(),"Id","OwnerId",md5("Id"::text),now(),now()+interval '1 day' FROM "Groups";
            INSERT INTO "AuditLogEntries" ("Id","GroupId","OccurredAtUtc","SubjectType","Operation","EntityKeyJson")
                SELECT gen_random_uuid(),"Id",now(),'Group','Added',to_json("Id")::text FROM "Groups";
            INSERT INTO "Expenses" ("Id","GroupId","CreatedByUserId","PayerId","Title","TotalAmount","CreatedAt","IsDraft","IsDeleted")
                SELECT gen_random_uuid(),g."Id",g."OwnerId",u."Id",'Кафе ' || n,100.01,now(),n%7=0,n%11=0
                FROM "Groups" g,generate_series(1,100) n,"Users" u WHERE u."TelegramId"=n%8+1;
            INSERT INTO "ExpenseShares" ("Id","ExpenseId","UserId","Amount","IsManuallySettled")
                SELECT gen_random_uuid(),e."Id",u."Id",CASE WHEN u."TelegramId"=8 THEN 60.01 ELSE 40 END,true
                FROM "Expenses" e,"Users" u WHERE u."TelegramId"=2 OR (u."TelegramId"=8 AND NOT e."IsDraft");
            INSERT INTO "Payments" ("Id","GroupId","CreatedByUserId","FromUserId","ToUserId","Amount","Timestamp","ExpenseId","IsDeleted")
                SELECT gen_random_uuid(),e."GroupId",e."CreatedByUserId",u."Id",e."PayerId",50.43,now(),
                    CASE WHEN e."IsDraft" THEN NULL ELSE e."Id" END,e."IsDeleted"
                FROM "Expenses" e,"Users" u WHERE u."TelegramId"=2 AND u."Id"<>e."PayerId";
            """);
        await MemberCutoverCheck.RehearseAsync(db);
        await using var restart = new AppDbContext(options);
        await restart.Database.MigrateAsync();
        Assert.Equal(40, await restart.GroupMembers.CountAsync());
        Assert.Equal(5, await restart.GroupMembers.CountAsync(m => m.RemovedAtUtc != null));
        Assert.Equal(500, await restart.Expenses.IgnoreQueryFilters().CountAsync());
        Assert.Equal(930, await restart.ExpenseShares.IgnoreQueryFilters().CountAsync());
        Assert.Equal(435, await restart.Payments.IgnoreQueryFilters().CountAsync());
    }
}
