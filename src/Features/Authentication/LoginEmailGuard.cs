using System.Threading.RateLimiting;

namespace Aptabase.Features.Authentication;

public interface ILoginEmailGuard
{
    // Whether one more login or registration link may be sent to this address. Counts it if so.
    bool TryAcquire(string email);
}

/// <summary>
/// Keeps the login and registration forms from being used to flood somebody's inbox. The
/// limit is per recipient because the per-IP limits rely on headers a caller can forge.
/// In memory per instance, so the effective limit is multiplied by the number of instances.
/// </summary>
public sealed class LoginEmailGuard : ILoginEmailGuard, IDisposable
{
    public const int PermitLimit = 3;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly EnvSettings _env;
    private readonly ILogger _logger;

    // Drops the limiters of idle addresses by itself
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(
        email => RateLimitPartition.GetFixedWindowLimiter(email, _ => new FixedWindowRateLimiterOptions
        {
            AutoReplenishment = true,
            PermitLimit = PermitLimit,
            Window = Window
        }));

    public LoginEmailGuard(EnvSettings env, ILogger<LoginEmailGuard> logger)
    {
        _env = env ?? throw new ArgumentNullException(nameof(env));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool TryAcquire(string email)
    {
        // Same normalization as the account lookup, so changing the case is not a new budget
        email = email.Trim().ToLower();

        // me+anything@ usually lands in the inbox of me@, so it shares its limit and its block
        var inbox = WithoutTag(email);

        if (_env.IsLoginEmailDisabledFor(email) || _env.IsLoginEmailDisabledFor(inbox))
        {
            _logger.LogWarning("Login email to {email} not sent: disabled for this address", email);
            return false;
        }

        using var lease = _limiter.AttemptAcquire(inbox);
        if (!lease.IsAcquired)
            _logger.LogWarning("Login email to {email} not sent: too many requests for this address", email);

        return lease.IsAcquired;
    }

    private static string WithoutTag(string email)
    {
        var at = email.LastIndexOf('@');
        var plus = email.IndexOf('+');
        return plus > 0 && plus < at ? email[..plus] + email[at..] : email;
    }

    public void Dispose() => _limiter.Dispose();
}
