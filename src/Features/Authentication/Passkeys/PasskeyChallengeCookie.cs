using Aptabase.Data;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Aptabase.Features.Authentication.Passkeys;

public enum PasskeyCeremony
{
    Register,
    SignIn
}

// Id makes the challenge single-use, see IAuthService.TryConsumeAuthTokenAsync
public record PasskeyChallenge(string Id, DateTime ExpiresAt, string State);

/// <summary>
/// Holds the challenge between the two requests of a ceremony, in a short-lived encrypted
/// cookie. Keeping it out of the database means an anonymous visitor cannot fill a table by
/// asking for challenges.
/// </summary>
public class PasskeyChallengeCookie
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private const string CookiePath = "/api/_auth/passkeys";
    private readonly IDataProtectionProvider _protection;

    public PasskeyChallengeCookie(IDataProtectionProvider protection)
    {
        _protection = protection ?? throw new ArgumentNullException(nameof(protection));
    }

    public void Set(HttpContext context, PasskeyCeremony ceremony, string state)
    {
        var challenge = new PasskeyChallenge(NanoId.New(), DateTime.UtcNow.Add(Lifetime), state);
        var value = Protector(ceremony).Protect(JsonSerializer.Serialize(challenge));
        context.Response.Cookies.Append(CookieName(ceremony), value, Options(context, Lifetime));
    }

    // Returns the pending challenge and removes it from the browser
    public PasskeyChallenge? Take(HttpContext context, PasskeyCeremony ceremony)
    {
        if (!context.Request.Cookies.TryGetValue(CookieName(ceremony), out var value) || string.IsNullOrEmpty(value))
            return null;

        context.Response.Cookies.Delete(CookieName(ceremony), Options(context, null));

        try
        {
            var challenge = JsonSerializer.Deserialize<PasskeyChallenge>(Protector(ceremony).Unprotect(value));
            return challenge?.ExpiresAt > DateTime.UtcNow ? challenge : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    // A purpose per ceremony, so that a challenge issued for one is refused by the other
    private IDataProtector Protector(PasskeyCeremony ceremony)
        => _protection.CreateProtector("Aptabase.Passkeys", ceremony.ToString(), "v1");

    private static string CookieName(PasskeyCeremony ceremony)
        => ceremony == PasskeyCeremony.Register ? "passkey-register" : "passkey-signin";

    private static CookieOptions Options(HttpContext context, TimeSpan? maxAge) => new()
    {
        HttpOnly = true,
        Secure = context.Request.IsHttps,
        SameSite = SameSiteMode.Strict,
        IsEssential = true,
        Path = CookiePath,
        MaxAge = maxAge,
    };
}
