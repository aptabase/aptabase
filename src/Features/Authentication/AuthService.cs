using Aptabase.Features.Notification;
using Aptabase.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using System.Security.Claims;
using Dapper;

namespace Aptabase.Features.Authentication;

public interface IAuthService
{
    Task<bool> SendSignInEmailAsync(string email, CancellationToken cancellationToken);
    Task SendRegisterEmailAsync(string name, string email, CancellationToken cancellationToken);
    Task SignInAsync(UserAccount user);
    Task SignOutAsync();
    Task<UserAccount?> FindUserByIdAsync(string id, CancellationToken cancellationToken);
    Task<UserAccount?> FindUserByEmailAsync(string email, CancellationToken cancellationToken);
    Task<UserAccount?> FindUserByOAuthProviderAsync(string providerName, string providerUid, CancellationToken cancellationToken);
    Task<UserAccount> FindOrCreateAccountWithOAuthAsync(string name, string email, string providerName, string providerUid, CancellationToken cancellationToken);
    Task<UserAccount> CreateAccountAsync(string name, string email, CancellationToken cancellationToken);
    Task AttachUserAuthProviderAsync(UserAccount user, string providerName, string providerUid, CancellationToken cancellationToken);
    Task DeleteUserByIdAsync(string id, CancellationToken cancellationToken);
    Task<bool> TryConsumeAuthTokenAsync(ParsedAuthToken token, CancellationToken cancellationToken);
}

public class AuthService : IAuthService
{
    private readonly ILogger _logger;
    private readonly IDbContext _db;
    private readonly IAuthTokenManager _tokenManager;
    private readonly EnvSettings _env;
    private readonly IEmailClient _emailClient;
    private readonly ILoginEmailGuard _loginEmailGuard;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public AuthService(
        ILogger<AuthService> logger,
        IDbContext db,
        EnvSettings env,
        IHttpContextAccessor httpContextAccessor,
        IEmailClient emailClient,
        ILoginEmailGuard loginEmailGuard,
        IAuthTokenManager tokenManager)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _env = env ?? throw new ArgumentNullException(nameof(env));
        _tokenManager = tokenManager ?? throw new ArgumentNullException(nameof(tokenManager));
        _emailClient = emailClient ?? throw new ArgumentNullException(nameof(emailClient));
        _loginEmailGuard = loginEmailGuard ?? throw new ArgumentNullException(nameof(loginEmailGuard));
        _db = db ?? throw new ArgumentNullException(nameof(db)); ;
    }

    public async Task<bool> SendSignInEmailAsync(string email, CancellationToken cancellationToken)
    {
        var user = await FindUserByEmailAsync(email, cancellationToken);
        if (user != null)
        {
            // Reported as sent, so the caller can not tell that the address is protected
            if (!_loginEmailGuard.TryAcquire(email))
                return true;

            var token = _tokenManager.CreateAuthToken(AuthTokenType.SignIn, user.Name, user.Email);
            await _emailClient.SendEmailAsync(email, "Log in to Aptabase", "SignIn", new()
            {
                { "name", user.Name },
                { "url", GenerateAuthUrl(token) }
            }, cancellationToken);

            return true;
        }

        return false;
    }

    public async Task SendRegisterEmailAsync(string name, string email, CancellationToken cancellationToken)
    {
        var user = await FindUserByEmailAsync(email, cancellationToken);
        if (user != null)
        {
            await SendSignInEmailAsync(email, cancellationToken);
            return;
        }

        if (!_loginEmailGuard.TryAcquire(email))
            return;

        var token = _tokenManager.CreateAuthToken(AuthTokenType.Register, name, email);

        await _emailClient.SendEmailAsync(email, "Confirm your registration", "Register", new()
        {
            { "name", name },
            { "url", GenerateAuthUrl(token) }
        }, cancellationToken);
    }

    public async Task<UserAccount> CreateAccountAsync(string name, string email, CancellationToken cancellationToken)
    {
        var userId = NanoId.New();
        var cmd = new CommandDefinition(
            "INSERT INTO users (id, name, email, free_quota) VALUES (@userId, @name, @email, 20000)",
            new { userId, name, email = email.ToLower() },
            cancellationToken: cancellationToken
        );
        
        await _db.Connection.ExecuteAsync(cmd);

        return new UserAccount(new UserIdentity(userId, name, email));
    }

    public async Task SignOutAsync()
    {
        if (_httpContextAccessor.HttpContext == null)
            return;

        await _httpContextAccessor.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    public async Task SignInAsync(UserAccount user)
    {
        if (_httpContextAccessor.HttpContext == null)
        {
            _logger.LogError("Tried to authenticate without an active HTTP Context");
            return;
        }

        var claims = new List<Claim>
        {
            new("id", user.Id),
            new("name", user.Name),
            new("email", user.Email),
        };

        var claimsIdentity = new ClaimsIdentity(
            claims, CookieAuthenticationDefaults.AuthenticationScheme);

        var authProperties = new AuthenticationProperties
        {
            ExpiresUtc = DateTime.UtcNow.AddDays(365),
            IsPersistent = true,
        };

        await _httpContextAccessor.HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(claimsIdentity),
            authProperties);
    }

    // Marks a sign-in / registration link as used. Returns false when the same link was already
    // redeemed, so that a leaked or replayed link can not be used a second time.
    public async Task<bool> TryConsumeAuthTokenAsync(ParsedAuthToken token, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;

        // Used ids only need to be remembered until the token itself has expired.
        await _db.Connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM auth_token_uses WHERE expires_at < @now",
            new { now },
            cancellationToken: cancellationToken
        ));

        var inserted = await _db.Connection.ExecuteAsync(new CommandDefinition(
            @"INSERT INTO auth_token_uses (token_id, expires_at, used_at)
              VALUES (@tokenId, @expiresAt, @now)
              ON CONFLICT (token_id) DO NOTHING",
            new { tokenId = token.Id, expiresAt = token.ExpiresAt, now },
            cancellationToken: cancellationToken
        ));

        return inserted == 1;
    }

    public Task DeleteUserByIdAsync(string id, CancellationToken cancellationToken)
    {
        var sql = @"
        BEGIN;
            DELETE FROM public.app_requests
            WHERE current_owner_id = @userId
            OR app_id IN (SELECT id FROM public.apps WHERE owner_id = @userId)
            OR target_user_email = (SELECT email FROM public.users WHERE id = @userId);

            DELETE FROM public.feature_flags
            WHERE app_id IN (SELECT id FROM public.apps WHERE owner_id = @userId);

            DELETE FROM public.app_shares 
            WHERE app_id IN (SELECT id FROM public.apps WHERE owner_id = @userId)
            OR email = (SELECT email FROM public.users WHERE id = @userId);

            DELETE FROM public.app_salts 
            WHERE app_id IN (SELECT id FROM public.apps WHERE owner_id = @userId);

            DELETE FROM public.query_api_usage
            WHERE owner_id = @userId
            OR app_id IN (SELECT id FROM public.apps WHERE owner_id = @userId)
            OR grant_id IN (SELECT id FROM public.oauth_grants WHERE subject_id = @userId);

            DELETE FROM public.oauth_tokens
            WHERE grant_id IN (SELECT id FROM public.oauth_grants WHERE subject_id = @userId);

            DELETE FROM public.oauth_grants
            WHERE subject_id = @userId;

            DELETE FROM public.blobs
            WHERE path IN (SELECT icon_path FROM public.apps WHERE owner_id = @userId AND icon_path IS NOT NULL);

            DELETE FROM public.apps 
            WHERE owner_id = @userId;

            DELETE FROM public.user_providers 
            WHERE user_id = @userId;

            DELETE FROM public.user_passkeys
            WHERE user_id = @userId;

            DELETE FROM public.subscriptions 
            WHERE owner_id = @userId;

            DELETE FROM public.users 
            WHERE id = @userId;
        COMMIT;";

        var cmd = new CommandDefinition(
            sql,
            new { userId = id },
            cancellationToken: cancellationToken
        );

        return _db.Connection.ExecuteAsync(cmd);
    }

    public async Task<UserAccount?> FindUserByIdAsync(string id, CancellationToken cancellationToken)
    {
        var cmd = new CommandDefinition($"SELECT id, name, email, lock_reason FROM users WHERE id = @id", new { id }, cancellationToken: cancellationToken);
        return await _db.Connection.QuerySingleOrDefaultAsync<UserAccount>(cmd);
    }

    public async Task<UserAccount?> FindUserByEmailAsync(string email, CancellationToken cancellationToken)
    {
        var cmd = new CommandDefinition($"SELECT id, name, email, lock_reason FROM users WHERE email = @email", new { email = email.ToLower() }, cancellationToken: cancellationToken);
        return await _db.Connection.QuerySingleOrDefaultAsync<UserAccount>(cmd);
    }

    public async Task<UserAccount> FindOrCreateAccountWithOAuthAsync(string name, string email, string providerName, string providerUid, CancellationToken cancellationToken)
    {
        var user = await FindUserByOAuthProviderAsync(providerName, providerUid, cancellationToken);
        if (user is not null)
            return user;

        user = await FindUserByEmailAsync(email, cancellationToken);
        if (user is not null)
        {
            await AttachUserAuthProviderAsync(user, providerName, providerUid, cancellationToken);
            return user;
        }

        user = await CreateAccountAsync(name, email, cancellationToken);
        await AttachUserAuthProviderAsync(user, providerName, providerUid, cancellationToken);
        return user;
    }

    public async Task<UserAccount?> FindUserByOAuthProviderAsync(string providerName, string providerUid, CancellationToken cancellationToken)
    {
        var cmd = new CommandDefinition($@"
            SELECT u.id, u.name, u.email, u.lock_reason
            FROM user_providers up
            INNER JOIN users u
            ON u.id = up.user_id
            WHERE up.provider_name = @name
            AND up.provider_uid = @uid", new { name = providerName, uid = providerUid }, cancellationToken: cancellationToken);
        return await _db.Connection.QuerySingleOrDefaultAsync<UserAccount>(cmd);
    }

    public Task AttachUserAuthProviderAsync(UserAccount user, string providerName, string providerUid, CancellationToken cancellationToken)
    {
        var cmd = new CommandDefinition($@"
            INSERT INTO user_providers (provider_name, provider_uid, user_id)
            VALUES (@providerName, @providerUid, @userId)", new { userId = user.Id, providerName, providerUid }, cancellationToken: cancellationToken);
        return _db.Connection.ExecuteAsync(cmd);
    }

    private string GenerateAuthUrl(string token) => $"{_env.SelfBaseUrl}/api/_auth/continue?token={token}";
}