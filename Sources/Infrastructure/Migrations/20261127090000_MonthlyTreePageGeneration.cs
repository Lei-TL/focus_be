using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace Infrastructure.Migrations;

// Separate table avoids adding a property to the M1 Users model; counters are
// changed in the same database transaction as every tree-visible mutation.
[DbContext(typeof(FocusDbContext))]
[Migration("20261127090000_MonthlyTreePageGeneration")]
public sealed class MonthlyTreePageGeneration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE monthly_tree_generations (
              user_id uuid PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
              generation bigint NOT NULL DEFAULT 0
            );
            CREATE FUNCTION focus_bump_tree_generation() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE owner uuid;
            BEGIN
              IF TG_TABLE_NAME = 'users' THEN
                IF TG_OP = 'UPDATE' AND NEW.seed IS NOT DISTINCT FROM OLD.seed
                    AND NEW.time_zone_id IS NOT DISTINCT FROM OLD.time_zone_id THEN RETURN NEW; END IF;
                owner := NEW.id;
              ELSIF TG_OP = 'DELETE' THEN owner := OLD.user_id;
              ELSE owner := NEW.user_id;
              END IF;
              IF NOT EXISTS (SELECT 1 FROM users WHERE id = owner) THEN
                IF TG_OP = 'DELETE' THEN RETURN OLD; ELSE RETURN NEW; END IF;
              END IF;
              INSERT INTO monthly_tree_generations (user_id, generation) VALUES (owner, 1)
              ON CONFLICT (user_id) DO UPDATE SET generation = monthly_tree_generations.generation + 1;
              IF TG_OP = 'DELETE' THEN RETURN OLD; ELSE RETURN NEW; END IF;
            END $$;
            CREATE TRIGGER focus_tree_gen_session AFTER INSERT OR UPDATE OR DELETE ON sessions
              FOR EACH ROW EXECUTE FUNCTION focus_bump_tree_generation();
            CREATE TRIGGER focus_tree_gen_work_item AFTER INSERT OR UPDATE OR DELETE ON work_items
              FOR EACH ROW EXECUTE FUNCTION focus_bump_tree_generation();
            CREATE TRIGGER focus_tree_gen_identity AFTER INSERT OR UPDATE OR DELETE ON monthly_trees
              FOR EACH ROW EXECUTE FUNCTION focus_bump_tree_generation();
            CREATE TRIGGER focus_tree_gen_user AFTER UPDATE OF seed, time_zone_id ON users
              FOR EACH ROW EXECUTE FUNCTION focus_bump_tree_generation();
            CREATE INDEX ix_sessions_tree_page ON sessions (user_id, scoring_local_date, id)
              WHERE status <> 0 AND scoring_local_date IS NOT NULL;
            CREATE INDEX ix_sessions_tree_streak ON sessions (user_id, scoring_local_date)
              WHERE tree_is_valid = true AND scoring_local_date IS NOT NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS focus_tree_gen_user ON users;
            DROP TRIGGER IF EXISTS focus_tree_gen_identity ON monthly_trees;
            DROP TRIGGER IF EXISTS focus_tree_gen_work_item ON work_items;
            DROP TRIGGER IF EXISTS focus_tree_gen_session ON sessions;
            DROP INDEX IF EXISTS ix_sessions_tree_page;
            DROP INDEX IF EXISTS ix_sessions_tree_streak;
            DROP FUNCTION IF EXISTS focus_bump_tree_generation();
            DROP TABLE IF EXISTS monthly_tree_generations;
            """);
    }
}
