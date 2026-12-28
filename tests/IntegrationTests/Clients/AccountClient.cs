using System.Net;
using AwesomeAssertions;
using Aptabase.Features.Apps;
using Aptabase.Features.Stats;

namespace Aptabase.IntegrationTests.Clients;

public class AccountClient
{
    private readonly HttpClient _client;

    public string Email { get; private set; } = "";

    // The underlying client, with this account's session cookie
    public HttpClient Http => _client;

    public AccountClient(HttpClient client)
    {
        _client = client;
    }

    public async Task CreateAccount(string name, string email)
    {
        Email = email.ToLower();
        var response = await _client.PostAsJsonAsync("/api/_auth/register", new { name, email });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var confirmUrl = await MailCatcher.GetLinkSentTo(email);
        response = await _client.GetAsync(confirmUrl);
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
    }

    // Opens a registration link that was not requested through the API. Sign-ups are rate
    // limited per address, which all tests share, so only a few of them can go through it.
    public async Task CreateAccountWithToken(string email, string token)
    {
        Email = email.ToLower();
        var response = await _client.GetAsync($"/api/_auth/continue?token={token}");
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
    }

    public async Task<Application> CreateApp(string name)
    {
        var response = await _client.PostAsJsonAsync("/api/_apps", new { name });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var apps = await _client.GetFromJsonAsync<Application[]>("/api/_apps");
        var app = apps?.FirstOrDefault(x => x.Name == name);
        return app ?? throw new Exception("No app found");
    }

    public async Task<HttpResponseMessage> Get(string url)
    {
        return await _client.GetAsync(url);
    }

    public async Task DeleteApp(string appId)
    {
        var response = await _client.DeleteAsync($"/api/_apps/{appId}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    public async Task ShareApp(string appId, string email)
    {
        var response = await _client.PutAsync($"/api/_apps/{appId}/shares/{Uri.EscapeDataString(email)}", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    public async Task<HttpResponseMessage> DeleteAccount()
    {
        return await _client.PostAsync("/api/_auth/account/delete", null);
    }

    public async Task<HttpResponseMessage> Post(string url, object body)
    {
        return await _client.PostAsJsonAsync(url, body);
    }

    public async Task<T> GetJson<T>(string url)
    {
        return await _client.GetFromJsonAsync<T>(url) ?? throw new Exception($"Empty response from {url}");
    }

    public async Task<HttpResponseMessage> Post(string url)
    {
        return await _client.PostAsync(url, null);
    }

    public async Task<HttpResponseMessage> GetKeyMetrics(string appId, string period)
    {
        return await _client.GetAsync($"/api/_stats/metrics?buildMode=release&period={period}&appId={appId}");
    }

    public async Task<long> CountEvents(string appId, string period)
    {
        var metrics = await _client.GetFromJsonAsync<KeyMetrics>($"/api/_stats/metrics?buildMode=release&period={period}&appId={appId}");
        return metrics?.Current.Events ?? 0;
    }

    public async Task<HttpResponseMessage> GetErrors(string appId)
    {
        return await _client.GetAsync($"/api/v0/apps/{appId}/errors?buildMode=release");
    }

    public async Task<HttpResponseMessage> GetErrorById(string appId, string errorId)
    {
        return await _client.GetAsync($"/api/v0/apps/{appId}/errors/{errorId}?buildMode=release");
    }

    public async Task<SessionTimeline?> GetSessionTimeline(string appId, object sessionId)
    {
        return await _client.GetFromJsonAsync<SessionTimeline>($"/api/_stats/live-session-details?buildMode=release&appId={appId}&sessionId={sessionId}");
    }
}