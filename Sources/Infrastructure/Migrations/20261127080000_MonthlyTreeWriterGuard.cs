using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

// Fail closed during a mixed-version rollout. This is a compatibility guard,
// not an authorization boundary: privileged SQL clients can set the marker.
[DbContext(typeof(FocusDbContext))]
[Migration("20261127080000_MonthlyTreeWriterGuard")]
public sealed class MonthlyTreeWriterGuard : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION focus_guard_monthly_tree_session_writer() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF OLD.status = 0 AND NEW.status <> 0 AND
                 (coalesce(current_setting('focus.monthly_tree_writer', true), '') <> '1'
                  OR NEW.tree_is_valid IS NULL OR NEW.tree_task_type IS NULL OR NEW.tree_branch_attached IS NULL) THEN
                RAISE EXCEPTION 'monthly tree compatible writer required for session close';
              END IF;
              RETURN NEW;
            END $$;
            CREATE TRIGGER focus_guard_monthly_tree_session_writer
              BEFORE UPDATE OF status ON sessions FOR EACH ROW EXECUTE FUNCTION focus_guard_monthly_tree_session_writer();

            CREATE FUNCTION focus_guard_monthly_tree_work_item_writer() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF (NEW.status IS DISTINCT FROM OLD.status OR NEW.type IS DISTINCT FROM OLD.type
                  OR NEW.title IS DISTINCT FROM OLD.title) AND
                 coalesce(current_setting('focus.monthly_tree_writer', true), '') <> '1' THEN
                RAISE EXCEPTION 'monthly tree compatible writer required for work item change';
              END IF;
              RETURN NEW;
            END $$;
            CREATE TRIGGER focus_guard_monthly_tree_work_item_writer
              BEFORE UPDATE OF status, type, title ON work_items FOR EACH ROW EXECUTE FUNCTION focus_guard_monthly_tree_work_item_writer();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS focus_guard_monthly_tree_session_writer ON sessions;
            DROP FUNCTION IF EXISTS focus_guard_monthly_tree_session_writer();
            DROP TRIGGER IF EXISTS focus_guard_monthly_tree_work_item_writer ON work_items;
            DROP FUNCTION IF EXISTS focus_guard_monthly_tree_work_item_writer();
            """);
    }
}
