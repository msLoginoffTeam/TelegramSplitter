using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExpandGroupMembers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "FromMemberId",
                table: "Payments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ToMemberId",
                table: "Payments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "GroupId",
                table: "ExpenseShares",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "MemberId",
                table: "ExpenseShares",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PayerMemberId",
                table: "Expenses",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_Expenses_GroupId_Id",
                table: "Expenses",
                columns: new[] { "GroupId", "Id" });

            migrationBuilder.CreateTable(
                name: "GroupMembers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DisplayName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ExpectedUsername = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    JoinedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RemovedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GroupMembers", x => x.Id);
                    table.UniqueConstraint("AK_GroupMembers_GroupId_Id", x => new { x.GroupId, x.Id });
                    table.CheckConstraint("CK_GroupMembers_ExpectedUsername", " \"ExpectedUsername\" IS NULL OR (\"UserId\" IS NULL AND \"ExpectedUsername\" ~ '^[a-z0-9_]+$') ");
                    table.CheckConstraint("CK_GroupMembers_Name", " \"UserId\" IS NOT NULL OR length(btrim(coalesce(\"DisplayName\", ''))) > 0 ");
                    table.ForeignKey(
                        name: "FK_GroupMembers_Groups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_GroupMembers_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MemberPermissions",
                columns: table => new
                {
                    MemberId = table.Column<Guid>(type: "uuid", nullable: false),
                    Permission = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MemberPermissions", x => new { x.MemberId, x.Permission });
                    table.ForeignKey(
                        name: "FK_MemberPermissions_GroupMembers_MemberId",
                        column: x => x.MemberId,
                        principalTable: "GroupMembers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_GroupId_FromMemberId",
                table: "Payments",
                columns: new[] { "GroupId", "FromMemberId" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_GroupId_ToMemberId",
                table: "Payments",
                columns: new[] { "GroupId", "ToMemberId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Payments_DifferentMembers",
                table: "Payments",
                sql: " \"FromMemberId\" <> \"ToMemberId\" ");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseShares_ExpenseId_MemberId",
                table: "ExpenseShares",
                columns: new[] { "ExpenseId", "MemberId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseShares_GroupId_ExpenseId",
                table: "ExpenseShares",
                columns: new[] { "GroupId", "ExpenseId" });

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseShares_GroupId_MemberId",
                table: "ExpenseShares",
                columns: new[] { "GroupId", "MemberId" });

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_GroupId_PayerMemberId",
                table: "Expenses",
                columns: new[] { "GroupId", "PayerMemberId" });

            migrationBuilder.CreateIndex(
                name: "IX_GroupMembers_GroupId_ExpectedUsername",
                table: "GroupMembers",
                columns: new[] { "GroupId", "ExpectedUsername" },
                unique: true,
                filter: " \"RemovedAtUtc\" IS NULL AND \"ExpectedUsername\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GroupMembers_GroupId_UserId",
                table: "GroupMembers",
                columns: new[] { "GroupId", "UserId" },
                unique: true,
                filter: " \"RemovedAtUtc\" IS NULL AND \"UserId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_GroupMembers_UserId",
                table: "GroupMembers",
                column: "UserId");

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_GroupMembers_GroupId_PayerMemberId",
                table: "Expenses",
                columns: new[] { "GroupId", "PayerMemberId" },
                principalTable: "GroupMembers",
                principalColumns: new[] { "GroupId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ExpenseShares_Expenses_GroupId_ExpenseId",
                table: "ExpenseShares",
                columns: new[] { "GroupId", "ExpenseId" },
                principalTable: "Expenses",
                principalColumns: new[] { "GroupId", "Id" },
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ExpenseShares_GroupMembers_GroupId_MemberId",
                table: "ExpenseShares",
                columns: new[] { "GroupId", "MemberId" },
                principalTable: "GroupMembers",
                principalColumns: new[] { "GroupId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Payments_GroupMembers_GroupId_FromMemberId",
                table: "Payments",
                columns: new[] { "GroupId", "FromMemberId" },
                principalTable: "GroupMembers",
                principalColumns: new[] { "GroupId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Payments_GroupMembers_GroupId_ToMemberId",
                table: "Payments",
                columns: new[] { "GroupId", "ToMemberId" },
                principalTable: "GroupMembers",
                principalColumns: new[] { "GroupId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_GroupMembers_GroupId_PayerMemberId",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_ExpenseShares_Expenses_GroupId_ExpenseId",
                table: "ExpenseShares");

            migrationBuilder.DropForeignKey(
                name: "FK_ExpenseShares_GroupMembers_GroupId_MemberId",
                table: "ExpenseShares");

            migrationBuilder.DropForeignKey(
                name: "FK_Payments_GroupMembers_GroupId_FromMemberId",
                table: "Payments");

            migrationBuilder.DropForeignKey(
                name: "FK_Payments_GroupMembers_GroupId_ToMemberId",
                table: "Payments");

            migrationBuilder.DropTable(
                name: "MemberPermissions");

            migrationBuilder.DropTable(
                name: "GroupMembers");

            migrationBuilder.DropIndex(
                name: "IX_Payments_GroupId_FromMemberId",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Payments_GroupId_ToMemberId",
                table: "Payments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Payments_DifferentMembers",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_ExpenseShares_ExpenseId_MemberId",
                table: "ExpenseShares");

            migrationBuilder.DropIndex(
                name: "IX_ExpenseShares_GroupId_ExpenseId",
                table: "ExpenseShares");

            migrationBuilder.DropIndex(
                name: "IX_ExpenseShares_GroupId_MemberId",
                table: "ExpenseShares");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_Expenses_GroupId_Id",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_GroupId_PayerMemberId",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "FromMemberId",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "ToMemberId",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "GroupId",
                table: "ExpenseShares");

            migrationBuilder.DropColumn(
                name: "MemberId",
                table: "ExpenseShares");

            migrationBuilder.DropColumn(
                name: "PayerMemberId",
                table: "Expenses");
        }
    }
}
