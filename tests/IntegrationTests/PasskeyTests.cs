using Aptabase.Features.Authentication;
using Aptabase.IntegrationTests.Clients;
using AwesomeAssertions;
using System.Net;
using System.Text.Json;
using Xunit;

namespace Aptabase.IntegrationTests;

[Collection("Integration Tests")]
public class PasskeyTests
{
    private readonly IntegrationTestsFixture _fixture;

    public PasskeyTests(IntegrationTestsFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Can_Register_A_Passkey_And_Sign_In_With_It()
    {
        var user = await NewUser();
        var passkey = await RegisterPasskey(user, "MacBook");

        var listed = await user.GetJson<PasskeyRow[]>("/api/_auth/passkeys");
        listed.Should().ContainSingle(x => x.Name == "MacBook" && x.LastUsedAt == null);

        var browser = _fixture.CreateClient();
        var response = await SignIn(browser, passkey);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Read(response)).GetProperty("redirectUrl").GetString().Should().Be("http://localhost:3000/");

        (await WhoAmI(browser)).Should().Be(user.Email);
        listed = await user.GetJson<PasskeyRow[]>("/api/_auth/passkeys");
        listed.Single().LastUsedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Options_Ask_For_A_Verified_And_Discoverable_Credential()
    {
        var create = await Options(_fixture.UserA.Http, "register");
        create.GetProperty("rp").GetProperty("id").GetString().Should().Be("localhost");
        create.GetProperty("user").GetProperty("name").GetString().Should().Be(_fixture.UserA.Email);
        var selection = create.GetProperty("authenticatorSelection");
        selection.GetProperty("residentKey").GetString().Should().Be("required");
        selection.GetProperty("userVerification").GetString().Should().Be("required");

        var get = await Options(_fixture.CreateClient(), "signin");
        get.GetProperty("rpId").GetString().Should().Be("localhost");
        get.GetProperty("userVerification").GetString().Should().Be("required");
    }

    [Fact]
    public async Task Registered_Passkeys_Are_Excluded_From_The_Next_Registration()
    {
        var user = await NewUser();
        await RegisterPasskey(user, "First");

        var options = await Options(user.Http, "register");
        options.GetProperty("excludeCredentials").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Managing_Passkeys_Requires_A_Session()
    {
        var anonymous = _fixture.CreateClient();
        (await anonymous.GetAsync("/api/_auth/passkeys")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.DeleteAsync("/api/_auth/passkeys/abc")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsync("/api/_auth/passkeys/register/options", null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsJsonAsync("/api/_auth/passkeys/register", new { name = "x", credential = new { } })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_Removed_Passkey_No_Longer_Signs_In()
    {
        var user = await NewUser();
        var passkey = await RegisterPasskey(user, "Lost phone");
        var id = (await user.GetJson<PasskeyRow[]>("/api/_auth/passkeys")).Single().Id;

        // Only by the account that owns it
        (await _fixture.UserB.Http.DeleteAsync($"/api/_auth/passkeys/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SignIn(_fixture.CreateClient(), passkey)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await user.Http.DeleteAsync($"/api/_auth/passkeys/{id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        await ShouldBeRefused(passkey);
    }

    [Fact]
    public async Task A_Sign_In_Cannot_Be_Replayed()
    {
        var passkey = await RegisterPasskey(await NewUser(), "Synced");

        // The attacker holds everything that was sent: the body and the challenge cookie
        var browser = _fixture.CreateClient();
        var optionsResponse = await browser.PostAsync("/api/_auth/passkeys/signin/options", null);
        var cookie = optionsResponse.Headers.GetValues("Set-Cookie").Single(x => x.StartsWith("passkey-signin=")).Split(';')[0];
        var credential = passkey.Get(await Read(optionsResponse));

        var body = new { credential };
        (await browser.PostAsJsonAsync("/api/_auth/passkeys/signin", body)).StatusCode.Should().Be(HttpStatusCode.OK);

        var attacker = _fixture.CreateClient();
        var replay = new HttpRequestMessage(HttpMethod.Post, "/api/_auth/passkeys/signin") { Content = JsonContent.Create(body) };
        replay.Headers.Add("Cookie", cookie);
        (await attacker.SendAsync(replay)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await attacker.GetAsync("/api/_auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task An_Answer_To_Another_Challenge_Is_Refused()
    {
        var passkey = await RegisterPasskey(await NewUser(), "Key");

        var stale = passkey.Get(await Options(_fixture.CreateClient(), "signin"));
        var browser = _fixture.CreateClient();
        (await browser.PostAsJsonAsync("/api/_auth/passkeys/signin", new { credential = stale })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await Options(browser, "signin");
        (await browser.PostAsJsonAsync("/api/_auth/passkeys/signin", new { credential = stale })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await browser.GetAsync("/api/_auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Another_Origin_Or_Domain_Or_An_Unverified_User_Is_Refused()
    {
        var passkey = await RegisterPasskey(await NewUser(), "Key");

        passkey.Origin = "https://aptabase.example";
        await ShouldBeRefused(passkey);

        // The same host on another port is another origin
        passkey.Origin = "http://localhost:4000";
        await ShouldBeRefused(passkey);
        passkey.Origin = "http://localhost:3000";

        passkey.RpId = "aptabase.example";
        await ShouldBeRefused(passkey);
        passkey.RpId = "localhost";

        passkey.VerifiesUser = false;
        await ShouldBeRefused(passkey);
        passkey.VerifiesUser = true;

        (await SignIn(_fixture.CreateClient(), passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_Signature_Counter_That_Does_Not_Advance_Is_Refused()
    {
        var passkey = await RegisterPasskey(await NewUser(), "Security key");

        passkey.SignCount = 5;
        (await SignIn(_fixture.CreateClient(), passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
        await ShouldBeRefused(passkey);

        passkey.SignCount = 6;
        (await SignIn(_fixture.CreateClient(), passkey)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_Credential_Is_Registered_Once()
    {
        var passkey = await RegisterPasskey(await NewUser(), "Key");

        var other = await NewUser();
        var credential = passkey.Create(await Options(other.Http, "register"));
        (await other.Post("/api/_auth/passkeys/register", new { name = "Copy", credential })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await other.GetJson<PasskeyRow[]>("/api/_auth/passkeys")).Should().BeEmpty();
    }

    [Fact]
    public async Task Malformed_Requests_Are_Refused()
    {
        var user = await NewUser();

        await Options(user.Http, "register");
        (await user.Post("/api/_auth/passkeys/register", new { name = "Key", credential = new { nope = true } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await Options(user.Http, "register");
        (await user.Post("/api/_auth/passkeys/register", new { name = "Key" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await user.Post("/api/_auth/passkeys/register", new { name = new string('a', 41), credential = new { } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var browser = _fixture.CreateClient();
        await Options(browser, "signin");
        (await browser.PostAsJsonAsync("/api/_auth/passkeys/signin", new { credential = "text" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await Options(browser, "signin");
        (await browser.PostAsJsonAsync("/api/_auth/passkeys/signin", new { })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Deleting_An_Account_Removes_Its_Passkeys()
    {
        var user = await NewUser();
        var passkey = await RegisterPasskey(user, "Key");

        (await user.DeleteAccount()).StatusCode.Should().Be(HttpStatusCode.OK);
        await ShouldBeRefused(passkey);

        // The session cookie is still there, but the account behind it is not
        (await user.Post("/api/_auth/passkeys/register/options")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<AccountClient> NewUser()
    {
        var user = new AccountClient(_fixture.CreateClient());
        var email = $"sansa.stark.{Guid.NewGuid()}@got.com";
        var token = _fixture.GetService<IAuthTokenManager>().CreateAuthToken(AuthTokenType.Register, "Sansa Stark", email);
        await user.CreateAccountWithToken(email, token);
        return user;
    }

    private static async Task<SoftwareAuthenticator> RegisterPasskey(AccountClient user, string name)
    {
        var passkey = new SoftwareAuthenticator();
        var credential = passkey.Create(await Options(user.Http, "register"));
        var response = await user.Post("/api/_auth/passkeys/register", new { name, credential });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return passkey;
    }

    private static async Task<JsonElement> Options(HttpClient client, string ceremony)
    {
        var response = await client.PostAsync($"/api/_auth/passkeys/{ceremony}/options", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await Read(response);
    }

    private static async Task<HttpResponseMessage> SignIn(HttpClient client, SoftwareAuthenticator passkey)
    {
        var credential = passkey.Get(await Options(client, "signin"));
        return await client.PostAsJsonAsync("/api/_auth/passkeys/signin", new { credential });
    }

    private async Task ShouldBeRefused(SoftwareAuthenticator passkey)
    {
        var browser = _fixture.CreateClient();
        (await SignIn(browser, passkey)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await browser.GetAsync("/api/_auth/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static async Task<string?> WhoAmI(HttpClient client)
        => (await client.GetFromJsonAsync<JsonElement>("/api/_auth/me")).GetProperty("email").GetString();

    private static Task<JsonElement> Read(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();

    private record PasskeyRow(string Id, string Name, DateTime CreatedAt, DateTime? LastUsedAt);
}
