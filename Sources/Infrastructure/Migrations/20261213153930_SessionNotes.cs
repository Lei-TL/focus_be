using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SessionNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "done",
                table: "sessions",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "handoff_source_context_version",
                table: "sessions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "handoff_source_version",
                table: "sessions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "next_action",
                table: "sessions",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "notes_version",
                table: "sessions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "quick_note",
                table: "sessions",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "done",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "handoff_source_context_version",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "handoff_source_version",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "next_action",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "notes_version",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "quick_note",
                table: "sessions");
        }
    }
}
