using System.Net;
using System.Text.Json;
using Aptabase.Features.Authentication;
using Aptabase.IntegrationTests.Clients;
using AwesomeAssertions;
using Xunit;

namespace Aptabase.IntegrationTests;

// Every request names its own IP, to stay clear of the per-IP limits other tests share
[Collection("Integration Tests")]
public class LoginEmailTests
{
    public const string DisabledEmail = "login.disabled@got.com";

    private readonly IntegrationTestsFixture _fixture;

    public LoginEmailTests(IntegrationTestsFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Changing_IP_Does_Not_Get_More_Emails_To_The_Same_Address()
    {
        var email = $"flooded.{Guid.NewGuid()}@got.com";
        await Register(email);
        var client = _fixture.CreateClient();
        await client.GetAsync(await MailCatcher.GetLinkSentTo(email));

        // Both forms spend the same allowance, and the refusal looks like a success
        for (var i = 0; i < 4; i++)
        {
            (await SignIn(email, NewIp())).StatusCode.Should().Be(HttpStatusCode.OK);
            await Register(email);
        }

        (await CountMessagesTo(email)).Should().Be(LoginEmailGuard.PermitLimit);
    }

    [Fact]
    public async Task A_Disabled_Address_Gets_No_Email()
    {
        var before = await CountMessagesTo(DisabledEmail);

        await Register(DisabledEmail);

        (await CountMessagesTo(DisabledEmail)).Should().Be(before);
    }

    [Fact]
    public async Task An_Address_With_A_Display_Name_Is_Refused()
    {
        var email = $"Any Name <{DisabledEmail}>";

        (await SignIn(email, NewIp())).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send("/api/_auth/register", new { name = "Sansa Stark", email }, NewIp())).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Sign_In_Is_Limited_Per_IP()
    {
        var ip = NewIp();
        for (var i = 0; i < 10; i++)
            (await SignIn($"nobody.{Guid.NewGuid()}@got.com", ip)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await SignIn($"nobody.{Guid.NewGuid()}@got.com", ip)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    private static string NewIp() => new IPAddress(Guid.NewGuid().ToByteArray()).ToString();

    private async Task Register(string email)
        => (await Send("/api/_auth/register", new { name = "Sansa Stark", email }, NewIp())).StatusCode.Should().Be(HttpStatusCode.OK);

    private Task<HttpResponseMessage> SignIn(string email, string ip) => Send("/api/_auth/signin", new { email }, ip);

    private Task<HttpResponseMessage> Send(string url, object body, string ip)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Real-Ip", ip);
        return _fixture.CreateClient().SendAsync(request);
    }

    private static async Task<int> CountMessagesTo(string email)
    {
        using var client = new HttpClient();
        var messages = await client.GetFromJsonAsync<JsonElement>("http://localhost:1080/messages");
        return messages.EnumerateArray().Count(m => m.GetProperty("recipients").EnumerateArray().Any(r => r.GetString() == $"<{email}>"));
    }
}
