using FluentMigrator;

namespace Aptabase.Data.Migrations;

[Migration(0021)]
public class UserPasskeys : Migration
{
    // One row per passkey (WebAuthn credential) a user can sign in with.
    // Only the public key is stored, the private key never leaves the authenticator.
    public override void Up()
    {
        Create.Table("user_passkeys")
            .WithNanoIdColumn("id").PrimaryKey()
            .WithNanoIdColumn("user_id").ForeignKey("users", "id")
            .WithColumn("credential_id").AsCustom("bytea").NotNullable()
            .WithColumn("public_key").AsCustom("bytea").NotNullable()
            .WithColumn("name").AsString(40).NotNullable()
            .WithColumn("sign_count").AsInt64().NotNullable()
            .WithColumn("transports").AsCustom("text[]").Nullable()
            .WithColumn("is_backup_eligible").AsBoolean().NotNullable()
            .WithColumn("is_backed_up").AsBoolean().NotNullable()
            .WithColumn("last_used_at").AsDateTimeOffset().Nullable()
            .WithTimestamps();

        Create.Index("idx_user_passkeys_credential_id")
            .OnTable("user_passkeys")
            .OnColumn("credential_id")
            .Unique();

        Create.Index("idx_user_passkeys_user_id")
            .OnTable("user_passkeys")
            .OnColumn("user_id");
    }

    public override void Down()
    {
        Delete.Table("user_passkeys");
    }
}
