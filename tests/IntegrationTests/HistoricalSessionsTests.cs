using System.Net;
using System.Text.Json;
using Xunit;
using AwesomeAssertions;

namespace Aptabase.IntegrationTests;

[Collection("Integration Tests")]
public class HistoricalSessionsTests
{
    private readonly IntegrationTestsFixture _fixture;

    public HistoricalSessionsTests(IntegrationTestsFixture fixture)
    {
        _fixture = fixture;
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
}
