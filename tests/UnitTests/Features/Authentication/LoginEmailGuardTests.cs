using Aptabase.Features;
using Aptabase.Features.Authentication;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aptabase.UnitTests.Features.Authentication;

public class LoginEmailGuardTests
{
    private static LoginEmailGuard Guard(string disabledFor = "")
    {
        var env = (EnvSettings)Activator.CreateInstance(typeof(EnvSettings), nonPublic: true)!;
        typeof(EnvSettings).GetProperty(nameof(EnvSettings.SignInEmailDisabledFor))!.SetValue(env, EnvSettings.ParseEmailList(disabledFor));
        return new LoginEmailGuard(env, NullLogger<LoginEmailGuard>.Instance);
    }

    [Fact]
    public void Each_address_has_its_own_limit_whatever_its_case()
    {
        using var guard = Guard();

        guard.TryAcquire("me@example.com").Should().BeTrue();
        guard.TryAcquire("ME@example.com").Should().BeTrue();
        guard.TryAcquire(" me@Example.com ").Should().BeTrue();
        guard.TryAcquire("Me@example.com").Should().BeFalse();

        guard.TryAcquire("other@example.com").Should().BeTrue();
    }

    [Fact]
    public void Plus_tags_share_the_limit_and_the_block_of_their_inbox()
    {
        using var guard = Guard("blocked@example.com");

        guard.TryAcquire("me+1@example.com").Should().BeTrue();
        guard.TryAcquire("me+2@example.com").Should().BeTrue();
        guard.TryAcquire("me@example.com").Should().BeTrue();
        guard.TryAcquire("me+3@example.com").Should().BeFalse();

        guard.TryAcquire("blocked+1@example.com").Should().BeFalse();
    }

    [Theory]
    [InlineData("me@example.com", true)]
    [InlineData(" Me.O'Neil+tag@mail.example.com ", true)]
    [InlineData("Any Name <me@example.com>", false)]
    [InlineData("<me@example.com>", false)]
    [InlineData("me@example.com(comment)", false)]
    [InlineData("\"me\"@example.com", false)]
    [InlineData("other,me@example.com", false)]
    [InlineData("me@example.com.", false)]
    [InlineData("me@example.com\nother", false)]
    [InlineData("me", false)]
    [InlineData("", false)]
    public void Only_bare_addresses_are_valid(string email, bool valid)
    {
        new PlainEmailAddressAttribute().IsValid(email).Should().Be(valid);
    }

    [Fact]
    public void Listed_addresses_get_nothing()
    {
        using var guard = Guard("me@example.com; Other@example.com");

        guard.TryAcquire("ME@example.com").Should().BeFalse();
        guard.TryAcquire("other@example.com").Should().BeFalse();
        guard.TryAcquire("third@example.com").Should().BeTrue();
    }
}
