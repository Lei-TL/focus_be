using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class GitHubLinkedWorkItems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "git_hub_issue_id",
                table: "work_items",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "git_hub_issue_number",
                table: "work_items",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "git_hub_repository",
                table: "work_items",
                type: "character varying(140)",
                maxLength: 140,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_work_items_owner_github_issue",
                table: "work_items",
                columns: new[] { "user_id", "git_hub_issue_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_work_items_owner_github_issue",
                table: "work_items");

            migrationBuilder.DropColumn(
                name: "git_hub_issue_id",
                table: "work_items");

            migrationBuilder.DropColumn(
                name: "git_hub_issue_number",
                table: "work_items");

            migrationBuilder.DropColumn(
                name: "git_hub_repository",
                table: "work_items");
        }
    }
}
