using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MonthlyTree : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "tree_branch_attached",
                table: "sessions",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "tree_is_valid",
                table: "sessions",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "tree_task_type",
                table: "sessions",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "monthly_trees",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    seed = table.Column<long>(type: "bigint", nullable: false),
                    rules_version = table.Column<int>(type: "integer", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_monthly_trees", x => x.id);
                    table.ForeignKey(
                        name: "FK_monthly_trees_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_monthly_trees_user_id_month",
                table: "monthly_trees",
                columns: new[] { "user_id", "month" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "monthly_trees");

            migrationBuilder.DropColumn(
                name: "tree_branch_attached",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "tree_is_valid",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "tree_task_type",
                table: "sessions");
        }
    }
}
