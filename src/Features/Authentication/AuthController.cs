using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Aptabase.Features.Billing;
using Microsoft.IdentityModel.Tokens;

namespace Aptabase.Features.Authentication;

public class SignInBodyRequest
{
    [EmailAddress]
    public string Email { get; set; } = "";
}

public class RegisterBodyRequest
{
    [StringLength(40, MinimumLength = 2)]
    public string Name { get; set; } = "";

    [EmailAddress]
    public string Email { get; set; } = "";
}

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AuthController : Controller
{
    private readonly ILogger _logger;
    private readonly EnvSettings _env;
    private readonly IAuthService _authService;
    private readonly IAuthTokenManager _tokenManager;
    private readonly ISubscriptionCanceller _subscriptionCanceller;

    public AuthController(
        ILogger<AuthController> logger,
        EnvSettings env,
        IAuthService authService,
        IAuthTokenManager tokenManager,
        ISubscriptionCanceller subscriptionCanceller)
    {
        _subscriptionCanceller = subscriptionCanceller ?? throw new ArgumentNullException(nameof(subscriptionCanceller));
        _env = env ?? throw new ArgumentNullException(nameof(env));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _authService = authService ?? throw new ArgumentNullException(nameof(authService));
        _tokenManager = tokenManager ?? throw new ArgumentNullException(nameof(tokenManager));
    }

    [HttpPost("/api/_auth/signin")]
    public async Task<IActionResult> SignIn([FromBody] SignInBodyRequest body, CancellationToken cancellationToken)
    {
        var found = await _authService.SendSignInEmailAsync(body.Email.Trim(), cancellationToken);

        if (!found)
            return NotFound(new { });

        return Ok(new { });
    }

    [HttpPost("/api/_auth/register")]
    [EnableRateLimiting("SignUp")]
    public async Task<IActionResult> Register([FromBody] RegisterBodyRequest body, CancellationToken cancellationToken)
    {
        await _authService.SendRegisterEmailAsync(body.Name.Trim(), body.Email.Trim(), cancellationToken);
        return Ok(new { });
    }

    [HttpGet("/api/_auth/github")]
    public IActionResult GitHub()
    {
        if (string.IsNullOrWhiteSpace(_env.OAuthGitHubClientId) || string.IsNullOrWhiteSpace(_env.OAuthGitHubClientSecret))
            return NotFound(new { });

        return Challenge(new AuthenticationProperties { RedirectUri = $"{_env.SelfBaseUrl}/" }, "github");
    }

    [HttpGet("/api/_auth/google")]
    public IActionResult Google()
    {
        if (string.IsNullOrWhiteSpace(_env.OAuthGoogleClientId) || string.IsNullOrWhiteSpace(_env.OAuthGoogleClientSecret))
            return NotFound(new { });

        return Challenge(new AuthenticationProperties { RedirectUri = $"{_env.SelfBaseUrl}/" }, "google");
    }

    [HttpGet("/api/_auth/providers")]
    public IActionResult Providers()
    {
        return Ok(new
        {
            github = !string.IsNullOrWhiteSpace(_env.OAuthGitHubClientId) && !string.IsNullOrWhiteSpace(_env.OAuthGitHubClientSecret),
            google = !string.IsNullOrWhiteSpace(_env.OAuthGoogleClientId) && !string.IsNullOrWhiteSpace(_env.OAuthGoogleClientSecret)
        });
    }

    [HttpGet("/api/_auth/me")]
    [IsAuthenticated]
    [EnableCors("AllowAptabaseCom")]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        var identity = this.GetCurrentUserIdentity();
        var user = await _authService.FindUserByIdAsync(identity.Id, cancellationToken);
        if (user is null)
            return NotFound();

        return Ok(user);
    }

    [HttpPost("/api/_auth/account/delete")]
    [IsAuthenticated]
    [EnableCors("AllowAptabaseCom")]
    public async Task<IActionResult> DeleteAccount(CancellationToken cancellationToken)
    {
        var identity = this.GetCurrentUserIdentity();
        var user = await _authService.FindUserByIdAsync(identity.Id, cancellationToken);
        if (user is null)
            return NotFound();

        // The subscriptions are cancelled at the payment provider first. Deleting the account
        // removes the only way its owner has to reach the billing portal, so a subscription
        // still running after that would keep charging with nothing left to stop it from.
        if (!await _subscriptionCanceller.TryCancelAll(identity, cancellationToken))
        {
            return Conflict(new
            {
                code = "subscription_not_cancelled",
                message = "We could not cancel your subscription, so your account was not deleted. Please try again, or cancel the subscription from the billing page first."
            });
        }

        // Past this point the subscriptions are gone at the provider, so the deletion is no
        // longer tied to the request: a dropped connection must not leave the account behind
        await _authService.DeleteUserByIdAsync(identity.Id, CancellationToken.None);

        return Ok(user);
    }

    [HttpPost("/api/_auth/signout")]
    public async Task<IActionResult> ForceSignOut()
    {
        await _authService.SignOutAsync();
        return Redirect($"{_env.SelfBaseUrl}/auth");
    }

    [HttpGet("/api/_auth/continue")]
    public async Task<IActionResult> HandleMagicLink([FromQuery] string token, CancellationToken cancellationToken)
    {
        try
        {
            var result = _tokenManager.ParseAuthToken(token);

            if (!await _authService.TryConsumeAuthTokenAsync(result, cancellationToken))
            {
                _logger.LogWarning("Refused reuse of auth token {tokenId} for {email}", result.Id, result.Email);
                return Redirect($"{_env.SelfBaseUrl}/auth?error=used");
            }

            var user = await _authService.FindUserByEmailAsync(result.Email, cancellationToken);

            if (result.Type == AuthTokenType.Register && user == null)
                user = await _authService.CreateAccountAsync(result.Name, result.Email, cancellationToken);

            if (user != null)
                await _authService.SignInAsync(user);
            else
                _logger.LogError("Tried to authenticate user with email {email}, but account was not found", result.Email);
        }
        catch (SecurityTokenExpiredException)
        {
            return Redirect($"{_env.SelfBaseUrl}/auth?error=expired");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unable to validate auth token");
            return Redirect($"{_env.SelfBaseUrl}/auth?error=invalid");
        }

        return Redirect($"{_env.SelfBaseUrl}/");
    }
}
