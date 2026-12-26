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
    public void Listed_addresses_get_nothing()
    {
        using var guard = Guard("me@example.com; Other@example.com");

        guard.TryAcquire("ME@example.com").Should().BeFalse();
        guard.TryAcquire("other@example.com").Should().BeFalse();
        guard.TryAcquire("third@example.com").Should().BeTrue();
    }
}
