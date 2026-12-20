using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BackfillGroupMembers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Run together with the cutover while legacy writers are stopped.
            migrationBuilder.Sql("""
                LOCK TABLE "Groups", "UserGroups", "GroupMemberPermissions", "Expenses",
                    "ExpenseShares", "Payments", "GroupMembers", "MemberPermissions"
                    IN SHARE ROW EXCLUSIVE MODE;
                DO $check$
                BEGIN
                    IF EXISTS (SELECT FROM "GroupMembers") THEN
                        RAISE EXCEPTION 'Expected empty GroupMembers before backfill';
                    END IF;
                    IF EXISTS (
                        SELECT FROM "Groups" g WHERE NOT EXISTS (
                            SELECT FROM "UserGroups" u
                            WHERE u."GroupId" = g."Id" AND u."UserId" = g."OwnerId")
                    ) THEN
                        RAISE EXCEPTION 'Group owner missing from UserGroups';
                    END IF;
                    IF EXISTS (
                        SELECT FROM "Payments" p JOIN "Expenses" e ON e."Id" = p."ExpenseId"
                        WHERE p."GroupId" <> e."GroupId"
                    ) THEN
                        RAISE EXCEPTION 'Payment and expense belong to different groups';
                    END IF;
                END $check$;

                -- Include soft-deleted operations. For former members RemovedAtUtc is
                -- the archival timestamp, not a reconstruction of their departure.
                WITH people AS (
                    SELECT "GroupId", "UserId" FROM "UserGroups"
                    UNION SELECT "GroupId", "PayerId" FROM "Expenses"
                    UNION SELECT e."GroupId", s."UserId" FROM "ExpenseShares" s
                        JOIN "Expenses" e ON e."Id" = s."ExpenseId"
                    UNION SELECT "GroupId", "FromUserId" FROM "Payments"
                    UNION SELECT "GroupId", "ToUserId" FROM "Payments"
                )
                INSERT INTO "GroupMembers" ("Id", "GroupId", "UserId", "RemovedAtUtc")
                SELECT gen_random_uuid(), p."GroupId", p."UserId",
                       CASE WHEN u."UserId" IS NULL THEN CURRENT_TIMESTAMP END
                FROM people p LEFT JOIN "UserGroups" u USING ("GroupId", "UserId");

                INSERT INTO "MemberPermissions" ("MemberId", "Permission")
                SELECT m."Id", p."Permission" FROM "GroupMemberPermissions" p
                JOIN "GroupMembers" m USING ("GroupId", "UserId");

                UPDATE "Expenses" e SET "PayerMemberId" = m."Id"
                FROM "GroupMembers" m
                WHERE (m."GroupId", m."UserId") = (e."GroupId", e."PayerId");

                UPDATE "ExpenseShares" s SET "GroupId" = e."GroupId", "MemberId" = m."Id"
                FROM "Expenses" e JOIN "GroupMembers" m ON m."GroupId" = e."GroupId"
                WHERE s."ExpenseId" = e."Id" AND s."UserId" = m."UserId";

                UPDATE "Payments" p SET "FromMemberId" = sender."Id", "ToMemberId" = recipient."Id"
                FROM "GroupMembers" sender, "GroupMembers" recipient
                WHERE (sender."GroupId", sender."UserId") = (p."GroupId", p."FromUserId")
                  AND (recipient."GroupId", recipient."UserId") = (p."GroupId", p."ToUserId");

                DO $verify$
                BEGIN
                    IF EXISTS (SELECT FROM "Expenses" WHERE "PayerMemberId" IS NULL)
                       OR EXISTS (SELECT FROM "ExpenseShares" WHERE "GroupId" IS NULL OR "MemberId" IS NULL)
                       OR EXISTS (SELECT FROM "Payments" WHERE "FromMemberId" IS NULL OR "ToMemberId" IS NULL)
                       OR (SELECT count(*) FROM "GroupMembers" WHERE "RemovedAtUtc" IS NULL)
                          <> (SELECT count(*) FROM "UserGroups")
                       OR (SELECT count(*) FROM "MemberPermissions")
                          <> (SELECT count(*) FROM "GroupMemberPermissions") THEN
                        RAISE EXCEPTION 'Incomplete group member backfill';
                    END IF;
                END $verify$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new System.NotSupportedException(
                "Member data may no longer fit the legacy schema. Restore the verified pre-cutover backup.");
        }
    }
}
