using System.Net;
using System.Text.Json;
using Xunit;
using AwesomeAssertions;
using Aptabase.Features.Apps;
using Aptabase.Features.Ingestion.Buffer;
using Aptabase.Features.Stats;
using Aptabase.IntegrationTests.Clients;

namespace Aptabase.IntegrationTests;

[Collection("Integration Tests")]
public class HistoricalSessionsTests
{
    private readonly IntegrationTestsFixture _fixture;
    private readonly EventBackgroundWritter _eventWritter;

    public HistoricalSessionsTests(IntegrationTestsFixture fixture)
    {
        _fixture = fixture;
        _eventWritter = _fixture.GetHostedService<EventBackgroundWritter>();
    }

    [Fact]
    public async Task Can_Query_First_Page_And_Valid_Cursors()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());

        var firstPage = await _fixture.UserA.Get($"/api/_stats/historical-sessions?buildMode=release&appId={app.Id}");
        firstPage.StatusCode.Should().Be(HttpStatusCode.OK);

        var nextCursor = await _fixture.UserA.Get(
            $"/api/_stats/historical-sessions?buildMode=release&appId={app.Id}&endDate=2026-12-12T10:00:00Z&sessionId=session-1");
        nextCursor.StatusCode.Should().Be(HttpStatusCode.OK);

        var prevCursor = await _fixture.UserA.Get(
            $"/api/_stats/historical-sessions?buildMode=release&appId={app.Id}&startDate=2026-12-12T10:00:00Z&sessionId=session-1");
        prevCursor.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("startDate=2026-12-05&endDate=2026-12-12")]
    [InlineData("startDate=2026-12-05&endDate=2026-12-12&sessionId=session-1")]
    [InlineData("startDate=2026-12-05")]
    [InlineData("endDate=2026-12-12")]
    [InlineData("sessionId=session-1")]
    [InlineData("sortBy=country")]
    [InlineData("sortBy=duration&sortDirection=sideways")]
    [InlineData("sortDirection=asc")]
    [InlineData("sortValueTo=10&sessionId=session-1")]
    [InlineData("sortBy=duration&sortValueTo=10")]
    [InlineData("sortBy=duration&sortValueTo=-1&sessionId=session-1")]
    [InlineData("sortBy=duration&sortValueTo=ten&sessionId=session-1")]
    [InlineData("sortBy=duration&sortValueFrom=1&sortValueTo=10&sessionId=session-1")]
    [InlineData("sortBy=duration&endDate=2026-12-12&sessionId=session-1")]
    public async Task Rejects_Invalid_Cursor_Combinations_With_Validation_Problem(string cursorQuery)
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());

        var response = await _fixture.UserA.Get(
            $"/api/_stats/historical-sessions?buildMode=release&appId={app.Id}&{cursorQuery}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("status").GetInt32().Should().Be(400);
        doc.RootElement.GetProperty("errors").EnumerateObject().Should().NotBeEmpty();
    }

    [Fact]
    public async Task Can_Page_Through_Sessions_In_Every_Order()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var expected = await SeedSessions(app);

        await AssertPages(app.Id, "", s => s.StartedAt, ascending: false, expected, "endDate", "startDate");
        await AssertPages(app.Id, "&sortBy=duration", s => s.Duration, ascending: false, expected, "sortValueTo", "sortValueFrom");
        await AssertPages(app.Id, "&sortBy=duration&sortDirection=asc", s => s.Duration, ascending: true, expected, "sortValueFrom", "sortValueTo");
        await AssertPages(app.Id, "&sortBy=events&sortDirection=desc", s => s.EventsCount, ascending: false, expected, "sortValueTo", "sortValueFrom");
        await AssertPages(app.Id, "&sortBy=events&sortDirection=asc", s => s.EventsCount, ascending: true, expected, "sortValueFrom", "sortValueTo");
    }

    [Fact]
    public async Task Can_Combine_Sort_With_Filters()
    {
        var app = await _fixture.UserA.CreateApp(Guid.NewGuid().ToString());
        var expected = await SeedSessions(app);

        var matching = await GetSessions(app.Id, "&sortBy=events&eventName=Odd&osName=macOS&appVersion=1.0.0");
        matching.Select(s => s.Id).Should().Equal(
            expected.Where((_, i) => i % 2 == 1)
                .OrderByDescending(s => s.EventsCount).ThenByDescending(s => s.Id, StringComparer.Ordinal)
                .Select(s => s.Id));

        var none = await GetSessions(app.Id, "&sortBy=events&eventName=Unknown");
        none.Should().BeEmpty();
    }

    // 12 sessions, so that there are two pages. Durations (including zero) and event counts
    // repeat within and across pages, which makes the session id decide the order.
    private async Task<List<LiveRecentSession>> SeedSessions(Application app)
    {
        var now = DateTime.UtcNow;
        var start = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, DateTimeKind.Utc).AddHours(-2);
        var sessions = new List<LiveRecentSession>();

        for (var i = 0; i < 12; i++)
        {
            var session = new LiveRecentSession
            {
                Id = Guid.NewGuid().ToString(),
                StartedAt = start.AddMinutes(i / 2),
                Duration = (ulong)(i / 4 * 30),
                EventsCount = (ulong)(2 + i % 3),
            };
            sessions.Add(session);

            var client = new IngestionClient(_fixture.CreateClient(), app.AppKey);
            client.SetSessionId(session.Id);

            for (ulong e = 1; e < session.EventsCount; e++)
                await client.TrackEvent(session.StartedAt, "Event", null);

            await client.TrackEvent(session.StartedAt.AddSeconds(session.Duration), i % 2 == 1 ? "Odd" : "Even", null);
        }

        await _eventWritter.FlushEvents();
        return sessions;
    }

    private async Task AssertPages<TKey>(
        string appId, string sort, Func<LiveRecentSession, TKey> key, bool ascending,
        List<LiveRecentSession> expected, string nextCursor, string previousCursor)
    {
        var ordered = ascending
            ? expected.OrderBy(key).ThenBy(s => s.Id, StringComparer.Ordinal)
            : expected.OrderByDescending(key).ThenByDescending(s => s.Id, StringComparer.Ordinal);
        var ids = ordered.Select(s => s.Id).ToList();

        var firstPage = await GetSessions(appId, sort);
        firstPage.Select(s => s.Id).Should().Equal(ids.Take(10));

        var nextPage = await GetSessions(appId, sort + Cursor(nextCursor, key(firstPage.Last()), firstPage.Last().Id));
        nextPage.Select(s => s.Id).Should().Equal(ids.Skip(10));

        // Previous pages are read backwards from the cursor
        var previousPage = await GetSessions(appId, sort + Cursor(previousCursor, key(nextPage.First()), nextPage.First().Id));
        previousPage.Select(s => s.Id).Reverse().Should().Equal(ids.Take(10));
    }

    private static string Cursor(string name, object? value, string sessionId)
    {
        var text = value is DateTime date ? date.ToString("yyyy-MM-ddTHH:mm:ss") : value?.ToString();
        return $"&{name}={text}&sessionId={sessionId}";
    }

    private async Task<LiveRecentSession[]> GetSessions(string appId, string query) =>
        await _fixture.UserA.GetJson<LiveRecentSession[]>(
            $"/api/_stats/historical-sessions?buildMode=release&appId={appId}{query}");
}
