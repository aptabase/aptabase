using Aptabase.Features.OAuth;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace Aptabase.Features.Authentication.Passkeys;

public class RegisterPasskeyBodyRequest
{
    [Required]
    [StringLength(40, MinimumLength = 1)]
    public string Name { get; set; } = "";

    public JsonElement Credential { get; set; }
}

public class PasskeySignInBodyRequest
{
    public JsonElement Credential { get; set; }
}

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class PasskeysController : Controller
{
    private readonly ILogger _logger;
    private readonly IAuthService _authService;
    private readonly IPasskeyHandler<UserAccount> _handler;
    private readonly PasskeyStore _store;
    private readonly PasskeyChallengeCookie _challenges;

    public PasskeysController(
        ILogger<PasskeysController> logger,
        IAuthService authService,
        IPasskeyHandler<UserAccount> handler,
        PasskeyStore store,
        PasskeyChallengeCookie challenges)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _authService = authService ?? throw new ArgumentNullException(nameof(authService));
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _challenges = challenges ?? throw new ArgumentNullException(nameof(challenges));
    }

    [HttpGet("/api/_auth/passkeys")]
    [IsAuthenticated]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        return Ok(await _store.ListAsync(this.GetCurrentUserIdentity().Id, cancellationToken));
    }

    [HttpDelete("/api/_auth/passkeys/{id}")]
    [IsAuthenticated]
    public async Task<IActionResult> Delete(string id, CancellationToken cancellationToken)
    {
        var deleted = await _store.DeleteAsync(this.GetCurrentUserIdentity().Id, id, cancellationToken);
        return deleted ? Ok(new { }) : NotFound(new { });
    }

    [HttpPost("/api/_auth/passkeys/register/options")]
    [IsAuthenticated]
    public async Task<IActionResult> RegisterOptions(CancellationToken cancellationToken)
    {
        // The session outlives a deleted account, so the account is looked up
        var user = await _authService.FindUserByIdAsync(this.GetCurrentUserIdentity().Id, cancellationToken);
        if (user is null)
            return NotFound(new { });

        var result = await _handler.MakeCreationOptionsAsync(
            new PasskeyUserEntity { Id = user.Id, Name = user.Email, DisplayName = user.Name }, HttpContext);

        _challenges.Set(HttpContext, PasskeyCeremony.Register, result.AttestationState ?? "");
        return Content(result.CreationOptionsJson, "application/json");
    }

    [HttpPost("/api/_auth/passkeys/register")]
    [IsAuthenticated]
    public async Task<IActionResult> Register([FromBody] RegisterPasskeyBodyRequest body, CancellationToken cancellationToken)
    {
        var userId = this.GetCurrentUserIdentity().Id;
        var challenge = _challenges.Take(HttpContext, PasskeyCeremony.Register);
        if (challenge is null || body.Credential.ValueKind != JsonValueKind.Object)
            return RegistrationFailed();

        var result = await _handler.PerformAttestationAsync(new PasskeyAttestationContext
        {
            HttpContext = HttpContext,
            CredentialJson = body.Credential.GetRawText(),
            AttestationState = challenge.State,
        });

        // The challenge names the account it was issued to. Someone else may have signed in since.
        if (!result.Succeeded || result.UserEntity?.Id != userId)
        {
            _logger.LogWarning(result.Failure, "Refused passkey registration for user {userId}", userId);
            return RegistrationFailed();
        }

        if (!await _authService.TryConsumeAuthTokenAsync(ToSingleUseToken(challenge), cancellationToken))
            return RegistrationFailed();

        if (!await _store.TryAddAsync(userId, body.Name.Trim(), result.Passkey!, cancellationToken))
            return RegistrationFailed();

        return Ok(new { });
    }

    // Takes no e-mail address: the authenticator offers the accounts it knows for this site,
    // so the answer reveals nothing about who has an account.
    [HttpPost("/api/_auth/passkeys/signin/options")]
    public async Task<IActionResult> SignInOptions()
    {
        var result = await _handler.MakeRequestOptionsAsync(null, HttpContext);

        _challenges.Set(HttpContext, PasskeyCeremony.SignIn, result.AssertionState ?? "");
        return Content(result.RequestOptionsJson, "application/json");
    }

    [HttpPost("/api/_auth/passkeys/signin")]
    public async Task<IActionResult> SignIn([FromBody] PasskeySignInBodyRequest body, CancellationToken cancellationToken)
    {
        var challenge = _challenges.Take(HttpContext, PasskeyCeremony.SignIn);
        if (challenge is null || body.Credential.ValueKind != JsonValueKind.Object)
            return SignInFailed();

        var result = await _handler.PerformAssertionAsync(new PasskeyAssertionContext
        {
            HttpContext = HttpContext,
            CredentialJson = body.Credential.GetRawText(),
            AssertionState = challenge.State,
        });

        if (!result.Succeeded)
        {
            _logger.LogWarning(result.Failure, "Refused passkey sign-in");
            return SignInFailed();
        }

        // Clearing the cookie does not stop a copied request from being sent again, and most
        // synced passkeys have no signature counter that would give a replay away.
        if (!await _authService.TryConsumeAuthTokenAsync(ToSingleUseToken(challenge), cancellationToken))
            return SignInFailed();

        if (!await _store.TryRecordUseAsync(result.User!.Id, result.Passkey!, cancellationToken))
            return SignInFailed();

        await _authService.SignInAsync(result.User);
        return Ok(new { redirectUrl = ConsentCookie.PostSignInUrl(HttpContext) });
    }

    private static ParsedAuthToken ToSingleUseToken(PasskeyChallenge challenge)
        => new() { Id = challenge.Id, ExpiresAt = challenge.ExpiresAt };

    private IActionResult RegistrationFailed()
        => BadRequest(new { error = "passkey_rejected", message = "The passkey could not be added. Please try again." });

    private IActionResult SignInFailed()
        => BadRequest(new { error = "passkey_rejected", message = "That passkey was not accepted. Please try again or sign in another way." });
}
