using FluentMigrator;

namespace Aptabase.Data.Migrations;

// Subscriptions can now come from Stripe as well as LemonSqueezy. Stripe identifies a
// subscription and a customer by a string (sub_..., cus_...), so those two columns become
// text. product_id and variant_id keep the LemonSqueezy numbers for both providers: every
// Stripe product carries them in its metadata.
[Migration(0017)]
public class SubscriptionProvider : Migration
{
    public override void Up()
    {
        Execute.Sql(@"ALTER TABLE subscriptions
                        ALTER COLUMN id TYPE text USING id::text,
                        ALTER COLUMN customer_id TYPE text USING customer_id::text");

        Alter.Table("subscriptions")
            .AddColumn("provider").AsString(20).NotNullable().WithDefaultValue("lemonsqueezy");
    }

    public override void Down()
    {
        Execute.Sql("DELETE FROM subscriptions WHERE provider <> 'lemonsqueezy'");
        Delete.Column("provider").FromTable("subscriptions");

        Execute.Sql(@"ALTER TABLE subscriptions
                        ALTER COLUMN id TYPE bigint USING id::bigint,
                        ALTER COLUMN customer_id TYPE bigint USING customer_id::bigint");
    }
}
