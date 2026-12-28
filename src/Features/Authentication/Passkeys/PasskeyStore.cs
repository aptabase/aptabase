using Aptabase.Data;
using Dapper;
using Microsoft.AspNetCore.Identity;

namespace Aptabase.Features.Authentication.Passkeys;

public class PasskeySummary
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
}

/// <summary>
/// Reads and writes passkeys. It implements the ASP.NET Core Identity store interface because
/// that is how the framework's WebAuthn implementation looks up users and credentials. Nothing
/// else of Identity is used, so the members that manage user accounts are not supported.
/// </summary>
public class PasskeyStore : IUserPasskeyStore<UserAccount>
{
    private readonly IDbContext _db;
    private readonly IAuthService _authService;

    public PasskeyStore(IDbContext db, IAuthService authService)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _authService = authService ?? throw new ArgumentNullException(nameof(authService));
    }

    public async Task<IEnumerable<PasskeySummary>> ListAsync(string userId, CancellationToken cancellationToken)
    {
        return await _db.Connection.QueryAsync<PasskeySummary>(new CommandDefinition(
            "SELECT id, name, created_at, last_used_at FROM user_passkeys WHERE user_id = @userId ORDER BY created_at",
            new { userId },
            cancellationToken: cancellationToken));
    }

    public async Task<bool> DeleteAsync(string userId, string id, CancellationToken cancellationToken)
    {
        var deleted = await _db.Connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM user_passkeys WHERE id = @id AND user_id = @userId",
            new { id, userId },
            cancellationToken: cancellationToken));
        return deleted == 1;
    }

    // Returns false when the credential is already registered, to this account or another one
    public async Task<bool> TryAddAsync(string userId, string name, UserPasskeyInfo passkey, CancellationToken cancellationToken)
    {
        var inserted = await _db.Connection.ExecuteAsync(new CommandDefinition(
            @"INSERT INTO user_passkeys (id, user_id, credential_id, public_key, name, sign_count, transports, is_backup_eligible, is_backed_up)
              VALUES (@id, @userId, @credentialId, @publicKey, @name, @signCount, @transports, @isBackupEligible, @isBackedUp)
              ON CONFLICT (credential_id) DO NOTHING",
            new
            {
                id = NanoId.New(),
                userId,
                credentialId = passkey.CredentialId,
                publicKey = passkey.PublicKey,
                name,
                signCount = (long)passkey.SignCount,
                transports = passkey.Transports,
                isBackupEligible = passkey.IsBackupEligible,
                isBackedUp = passkey.IsBackedUp,
            },
            cancellationToken: cancellationToken));
        return inserted == 1;
    }

    // Records a sign-in. The counter is compared again in the statement, so that of two
    // concurrent sign-ins presenting the same counter only one goes through. Authenticators
    // that do not count, which is most synced passkeys, always report zero.
    public async Task<bool> TryRecordUseAsync(string userId, UserPasskeyInfo passkey, CancellationToken cancellationToken)
    {
        var updated = await _db.Connection.ExecuteAsync(new CommandDefinition(
            @"UPDATE user_passkeys
              SET sign_count = @signCount, is_backed_up = @isBackedUp, last_used_at = now(), modified_at = now()
              WHERE credential_id = @credentialId AND user_id = @userId
              AND (sign_count < @signCount OR (sign_count = 0 AND @signCount = 0))",
            new
            {
                userId,
                credentialId = passkey.CredentialId,
                signCount = (long)passkey.SignCount,
                isBackedUp = passkey.IsBackedUp,
            },
            cancellationToken: cancellationToken));
        return updated == 1;
    }

    public async Task<IList<UserPasskeyInfo>> GetPasskeysAsync(UserAccount user, CancellationToken cancellationToken)
    {
        var rows = await _db.Connection.QueryAsync<PasskeyRow>(new CommandDefinition(
            $"{SelectPasskey} WHERE user_id = @userId",
            new { userId = user.Id },
            cancellationToken: cancellationToken));
        return rows.Select(x => x.ToPasskeyInfo()).ToList();
    }

    public async Task<UserPasskeyInfo?> FindPasskeyAsync(UserAccount user, byte[] credentialId, CancellationToken cancellationToken)
    {
        var row = await _db.Connection.QuerySingleOrDefaultAsync<PasskeyRow>(new CommandDefinition(
            $"{SelectPasskey} WHERE user_id = @userId AND credential_id = @credentialId",
            new { userId = user.Id, credentialId },
            cancellationToken: cancellationToken));
        return row?.ToPasskeyInfo();
    }

    public async Task<UserAccount?> FindByPasskeyIdAsync(byte[] credentialId, CancellationToken cancellationToken)
    {
        return await _db.Connection.QuerySingleOrDefaultAsync<UserAccount>(new CommandDefinition(
            @"SELECT u.id, u.name, u.email, u.lock_reason
              FROM user_passkeys p
              INNER JOIN users u
              ON u.id = p.user_id
              WHERE p.credential_id = @credentialId",
            new { credentialId },
            cancellationToken: cancellationToken));
    }

    public Task<UserAccount?> FindByIdAsync(string userId, CancellationToken cancellationToken)
        => _authService.FindUserByIdAsync(userId, cancellationToken);

    public Task<string> GetUserIdAsync(UserAccount user, CancellationToken cancellationToken) => Task.FromResult(user.Id);
    public Task<string?> GetUserNameAsync(UserAccount user, CancellationToken cancellationToken) => Task.FromResult<string?>(user.Email);
    public Task<string?> GetNormalizedUserNameAsync(UserAccount user, CancellationToken cancellationToken) => Task.FromResult<string?>(user.Email);

    // Accounts are managed by AuthService, and passkeys through the methods above
    public Task AddOrUpdatePasskeyAsync(UserAccount user, UserPasskeyInfo passkey, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task RemovePasskeyAsync(UserAccount user, byte[] credentialId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<UserAccount?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task SetUserNameAsync(UserAccount user, string? userName, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task SetNormalizedUserNameAsync(UserAccount user, string? normalizedName, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IdentityResult> CreateAsync(UserAccount user, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IdentityResult> UpdateAsync(UserAccount user, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IdentityResult> DeleteAsync(UserAccount user, CancellationToken cancellationToken) => throw new NotSupportedException();

    public void Dispose() => GC.SuppressFinalize(this);

    private const string SelectPasskey =
        "SELECT credential_id, public_key, name, created_at, sign_count, transports, is_backup_eligible, is_backed_up FROM user_passkeys";

    private class PasskeyRow
    {
        public byte[] CredentialId { get; set; } = [];
        public byte[] PublicKey { get; set; } = [];
        public string Name { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public long SignCount { get; set; }
        public string[]? Transports { get; set; }
        public bool IsBackupEligible { get; set; }
        public bool IsBackedUp { get; set; }

        // User verification is required on registration, so it holds for every stored passkey.
        // The attestation is not verified, and therefore not kept.
        public UserPasskeyInfo ToPasskeyInfo() => new(
            CredentialId, PublicKey, CreatedAt, (uint)SignCount, Transports,
            isUserVerified: true, IsBackupEligible, IsBackedUp,
            attestationObject: [], clientDataJson: [])
        { Name = Name };
    }
}
