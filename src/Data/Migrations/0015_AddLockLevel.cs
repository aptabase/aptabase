using FluentMigrator;

namespace Aptabase.Data.Migrations;

[Migration(0015)]
public class AddLockLevel : Migration
{
    // A lock now has a level. A soft lock ('S') hides the dashboard, a hard lock ('H') also
    // drops incoming events, which is what every lock did until now.
    public override void Up()
    {
        Alter.Table("users")
            .AddColumn("lock_level").AsFixedLengthString(1).Nullable()
            .AddColumn("locked_at").AsDateTimeOffset().Nullable()
            .AddColumn("last_overuse_at").AsDateTimeOffset().Nullable();

        // Every existing lock stays what it was: a hard lock. Only locks applied from now on start soft.
        Execute.Sql("UPDATE users SET lock_level = 'H', locked_at = now() WHERE lock_reason IS NOT NULL");
        Execute.Sql("UPDATE users SET last_overuse_at = now() WHERE lock_reason = 'O'");
    }

    public override void Down()
    {
        Delete.Column("lock_level").FromTable("users");
        Delete.Column("locked_at").FromTable("users");
        Delete.Column("last_overuse_at").FromTable("users");
    }
}
