using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class WorkItemDevelopmentContext : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "branch_name",
                table: "work_items",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "context_version",
                table: "work_items",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "file_path",
                table: "work_items",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "issue_key",
                table: "work_items",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "next_action",
                table: "work_items",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "project_name",
                table: "work_items",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "branch_name",
                table: "work_items");

            migrationBuilder.DropColumn(
                name: "context_version",
                table: "work_items");

            migrationBuilder.DropColumn(
                name: "file_path",
                table: "work_items");

            migrationBuilder.DropColumn(
                name: "issue_key",
                table: "work_items");

            migrationBuilder.DropColumn(
                name: "next_action",
                table: "work_items");

            migrationBuilder.DropColumn(
                name: "project_name",
                table: "work_items");
        }
    }
}
