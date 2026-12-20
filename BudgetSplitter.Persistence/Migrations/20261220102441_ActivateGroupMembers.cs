using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ActivateGroupMembers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No writes from a legacy app are allowed between backfill and cutover.
            migrationBuilder.Sql("""
                LOCK TABLE "UserGroups", "GroupMemberPermissions", "GroupMembers", "MemberPermissions",
                    "Expenses", "ExpenseShares", "Payments" IN SHARE ROW EXCLUSIVE MODE;
                DO $cutover$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM "UserGroups" u FULL JOIN
                            (SELECT * FROM "GroupMembers" WHERE "RemovedAtUtc" IS NULL) m
                            USING ("GroupId", "UserId")
                        WHERE u."UserId" IS NULL OR m."Id" IS NULL
                    ) OR EXISTS (
                        SELECT 1 FROM "GroupMemberPermissions" p FULL JOIN
                            (SELECT m."GroupId", m."UserId", r."Permission", r."MemberId"
                             FROM "MemberPermissions" r JOIN "GroupMembers" m ON m."Id" = r."MemberId") n
                            USING ("GroupId", "UserId", "Permission")
                        WHERE p."UserId" IS NULL OR n."MemberId" IS NULL
                    ) OR EXISTS (
                        SELECT 1 FROM "Expenses" e JOIN "GroupMembers" m ON m."Id" = e."PayerMemberId"
                        WHERE m."UserId" IS DISTINCT FROM e."PayerId"
                    ) OR EXISTS (
                        SELECT 1 FROM "ExpenseShares" s JOIN "GroupMembers" m ON m."Id" = s."MemberId"
                        WHERE m."UserId" IS DISTINCT FROM s."UserId"
                    ) OR EXISTS (
                        SELECT 1 FROM "Payments" p JOIN "GroupMembers" f ON f."Id" = p."FromMemberId"
                        JOIN "GroupMembers" t ON t."Id" = p."ToMemberId"
                        WHERE f."UserId" IS DISTINCT FROM p."FromUserId" OR t."UserId" IS DISTINCT FROM p."ToUserId"
                    ) THEN
                        RAISE EXCEPTION 'Group member backfill differs from legacy data; aborting cutover';
                    END IF;
                END $cutover$;
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "ToUserId",
                table: "Payments",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "ToMemberId",
                table: "Payments",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "FromUserId",
                table: "Payments",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "FromMemberId",
                table: "Payments",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "UserId",
                table: "ExpenseShares",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "MemberId",
                table: "ExpenseShares",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "GroupId",
                table: "ExpenseShares",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "PayerMemberId",
                table: "Expenses",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "PayerId",
                table: "Expenses",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
            => throw new NotSupportedException("Restore the pre-cutover backup; guest operations have no legacy account.");
    }
}
