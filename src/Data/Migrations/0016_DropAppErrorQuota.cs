using FluentMigrator;

namespace Aptabase.Data.Migrations;

[Migration(0016)]
public class DropAppErrorQuota : Migration
{
    // The error quota is now one number per account, held in code and compared against the sum
    // of the owner's apps.error_count. The per-app limit is no longer read.
    public override void Up()
    {
        Delete.Column("error_quota").FromTable("apps");
    }

    public override void Down()
    {
        Alter.Table("apps")
            .AddColumn("error_quota").AsInt32().WithDefaultValue(10000);
    }
}
