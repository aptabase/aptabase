using Aptabase.Features;
using AwesomeAssertions;
using Xunit;

namespace Aptabase.UnitTests.Features.Billing;

public class StripeAllowedEmailsTests
{
    // EnvSettings is only populated from environment variables, so tests fill an instance
    // made through its private constructor
    private static EnvSettings Env(string secretKey, string allowedEmails)
    {
        var env = (EnvSettings)Activator.CreateInstance(typeof(EnvSettings), nonPublic: true)!;
        typeof(EnvSettings).GetProperty(nameof(EnvSettings.StripeSecretKey))!.SetValue(env, secretKey);
        typeof(EnvSettings).GetProperty(nameof(EnvSettings.StripeAllowedEmails))!.SetValue(env, EnvSettings.ParseEmailList(allowedEmails));
        return env;
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" ; , ")]
    public void An_empty_list_enables_stripe_for_everyone(string allowed)
    {
        Env("sk_test_x", allowed).IsStripeEnabledFor("anyone@example.com").Should().BeTrue();
    }

    [Theory]
    [InlineData("me@example.com")]
    [InlineData("ME@Example.com")]
    [InlineData(" other@example.com ")]
    public void A_list_enables_stripe_for_the_listed_accounts_only(string email)
    {
        var env = Env("sk_test_x", "me@example.com; other@example.com,third@example.com");

        env.IsStripeEnabledFor(email).Should().BeTrue();
        env.IsStripeEnabledFor("third@example.com").Should().BeTrue();
        env.IsStripeEnabledFor("someone.else@example.com").Should().BeFalse();
        // No partial matches
        env.IsStripeEnabledFor("e@example.com").Should().BeFalse();
    }

    [Fact]
    public void Nobody_gets_stripe_without_the_secret_key()
    {
        Env("", "").IsStripeEnabledFor("me@example.com").Should().BeFalse();
        Env("", "me@example.com").IsStripeEnabledFor("me@example.com").Should().BeFalse();
    }
}
