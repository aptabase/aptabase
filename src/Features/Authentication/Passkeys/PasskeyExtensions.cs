using Aptabase.Features.Authentication;
using Aptabase.Features.Authentication.Passkeys;
using Microsoft.AspNetCore.Identity;

namespace Aptabase.Features;

public static class PasskeyExtensions
{
    public static IServiceCollection AddPasskeys(this IServiceCollection services, EnvSettings env)
    {
        // Only the WebAuthn implementation of ASP.NET Core Identity is used, and the
        // UserManager it needs to find users. Sessions stay with AuthService.
        services.AddScoped<PasskeyStore>();
        services.AddScoped<IUserStore<UserAccount>>(sp => sp.GetRequiredService<PasskeyStore>());
        services.AddIdentityCore<UserAccount>();
        services.AddScoped<IPasskeyHandler<UserAccount>, PasskeyHandler<UserAccount>>();
        services.AddSingleton<PasskeyChallengeCookie>();

        services.Configure<IdentityPasskeyOptions>(options =>
        {
            // Both come from BASE_URL and never from the request, whose host may be set by the caller
            options.ServerDomain = new Uri(env.SelfBaseUrl).Host;
            options.ValidateOrigin = context => ValueTask.FromResult(
                !context.CrossOrigin && string.Equals(context.Origin, env.Origin, StringComparison.OrdinalIgnoreCase));

            // The passkey replaces the e-mail link, so it has to be found without an e-mail
            // address and the authenticator has to verify the person (biometrics or PIN)
            options.ResidentKeyRequirement = "required";
            options.UserVerificationRequirement = "required";
            options.AuthenticatorTimeout = PasskeyChallengeCookie.Lifetime;
        });

        return services;
    }
}
