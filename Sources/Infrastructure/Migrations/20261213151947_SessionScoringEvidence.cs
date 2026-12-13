using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SessionScoringEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "daily_cap_applied",
                table: "sessions",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tree_project_name",
                table: "sessions",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "daily_cap_applied",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "tree_project_name",
                table: "sessions");
        }
    }
}
