using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class M4_Scoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "actual_seconds",
                table: "work_items",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "credited_seconds",
                table: "sessions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "effective_seconds",
                table: "sessions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<double>(
                name: "growth_delta",
                table: "sessions",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "quality_score",
                table: "sessions",
                type: "double precision",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<int>(
                name: "scoring_flags",
                table: "sessions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateOnly>(
                name: "scoring_local_date",
                table: "sessions",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "scoring_status",
                table: "sessions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "config_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    value = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    value_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    description = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_config_entries", x => x.id);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_items_actual",
                table: "work_items",
                sql: "actual_seconds >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_sessions_user_id_scoring_local_date",
                table: "sessions",
                columns: new[] { "user_id", "scoring_local_date" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_sessions_scoring",
                table: "sessions",
                sql: "effective_seconds >= 0 AND quality_score >= 0 AND quality_score <= 1 AND growth_delta >= 0 AND (credited_seconds IS NULL OR credited_seconds >= 0) AND scoring_status IN (0, 1) AND scoring_flags >= 0 AND scoring_flags <= 31");

            migrationBuilder.CreateIndex(
                name: "IX_config_entries_key",
                table: "config_entries",
                column: "key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "config_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_items_actual",
                table: "work_items");

            migrationBuilder.DropIndex(
                name: "IX_sessions_user_id_scoring_local_date",
                table: "sessions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sessions_scoring",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "actual_seconds",
                table: "work_items");

            migrationBuilder.DropColumn(
                name: "credited_seconds",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "effective_seconds",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "growth_delta",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "quality_score",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "scoring_flags",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "scoring_local_date",
                table: "sessions");

            migrationBuilder.DropColumn(
                name: "scoring_status",
                table: "sessions");
        }
    }
}
