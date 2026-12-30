using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MonthlyTreeTitleCapture : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "tree_work_item_title",
                table: "sessions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);
            // A writer which understands the earlier compatibility marker but not
            // title capture must not silently create a new untraceable close.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION focus_guard_monthly_tree_session_writer() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF OLD.status = 0 AND NEW.status <> 0 AND
                     (coalesce(current_setting('focus.monthly_tree_writer', true), '') <> '1'
                      OR NEW.tree_is_valid IS NULL OR NEW.tree_task_type IS NULL
                      OR NEW.tree_branch_attached IS NULL OR NEW.tree_work_item_title IS NULL) THEN
                    RAISE EXCEPTION 'monthly tree compatible writer required for session close';
                  END IF;
                  RETURN NEW;
                END $$;
                CREATE INDEX ix_sessions_tree_item_history ON sessions (user_id, work_item_id, scoring_local_date, id)
                  WHERE status <> 0 AND scoring_local_date IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX IF EXISTS ix_sessions_tree_item_history;
                CREATE OR REPLACE FUNCTION focus_guard_monthly_tree_session_writer() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF OLD.status = 0 AND NEW.status <> 0 AND
                     (coalesce(current_setting('focus.monthly_tree_writer', true), '') <> '1'
                      OR NEW.tree_is_valid IS NULL OR NEW.tree_task_type IS NULL OR NEW.tree_branch_attached IS NULL) THEN
                    RAISE EXCEPTION 'monthly tree compatible writer required for session close';
                  END IF;
                  RETURN NEW;
                END $$;
                """);
            migrationBuilder.DropColumn(
                name: "tree_work_item_title",
                table: "sessions");
        }
    }
}
