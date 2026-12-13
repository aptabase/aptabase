using System.Runtime.CompilerServices;
using Xunit;
using Moq;
using AwesomeAssertions;
using Aptabase.Features.GeoIP;
using Aptabase.Features.Stats;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Aptabase.UnitTests.Features.Stats;

public class HistoricalSessionsValidationTests
{
    private const string AppId = "A-EU-1234567890";

    private readonly Mock<IQueryClient> _queryClient = new();

    public HistoricalSessionsValidationTests()
    {
        _queryClient
            .Setup(q => q.NamedQueryAsync<LiveRecentSession>(
                "historical_sessions__v1",
                It.IsAny<object>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<LiveRecentSession>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Should_Allow_First_Page_Without_Cursor(string? sessionId)
    {
        object? capturedArgs = null;
        _queryClient
            .Setup(q => q.NamedQueryAsync<LiveRecentSession>(
                "historical_sessions__v1",
                It.IsAny<object>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, object, CancellationToken>((_, args, _) => capturedArgs = args)
            .ReturnsAsync(Array.Empty<LiveRecentSession>());

        var controller = CreateController();

        var result = await controller.HistoricalSessions(new QueryParams
        {
            AppId = AppId,
            BuildMode = "release",
            SessionId = sessionId,
        }, default);

        result.Should().BeOfType<OkObjectResult>();
        capturedArgs.Should().NotBeNull();
        GetArg(capturedArgs!, "session_id").Should().BeNull();
        GetArg(capturedArgs!, "date_from").Should().BeNull();
        GetArg(capturedArgs!, "date_to").Should().BeNull();
    }

    [Fact]
    public async Task Should_Allow_StartDate_Cursor_With_SessionId()
    {
        object? capturedArgs = null;
        _queryClient
            .Setup(q => q.NamedQueryAsync<LiveRecentSession>(
                "historical_sessions__v1",
                It.IsAny<object>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, object, CancellationToken>((_, args, _) => capturedArgs = args)
            .ReturnsAsync(Array.Empty<LiveRecentSession>());

        var controller = CreateController();
        var cursorDate = new DateTime(2026, 12, 12, 10, 15, 30, DateTimeKind.Utc);

        var result = await controller.HistoricalSessions(new QueryParams
        {
            AppId = AppId,
            BuildMode = "release",
            StartDate = cursorDate,
            SessionId = "session-abc",
        }, default);

        result.Should().BeOfType<OkObjectResult>();
        capturedArgs.Should().NotBeNull();
        GetArg(capturedArgs!, "session_id").Should().Be("session-abc");
        GetArg(capturedArgs!, "date_from").Should().Be("2026-12-12 10:15:30");
        GetArg(capturedArgs!, "date_to").Should().BeNull();
    }

    [Fact]
    public async Task Should_Allow_EndDate_Cursor_With_SessionId()
    {
        object? capturedArgs = null;
        _queryClient
            .Setup(q => q.NamedQueryAsync<LiveRecentSession>(
                "historical_sessions__v1",
                It.IsAny<object>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, object, CancellationToken>((_, args, _) => capturedArgs = args)
            .ReturnsAsync(Array.Empty<LiveRecentSession>());

        var controller = CreateController();
        var cursorDate = new DateTime(2026, 12, 12, 10, 15, 30, DateTimeKind.Utc);

        var result = await controller.HistoricalSessions(new QueryParams
        {
            AppId = AppId,
            BuildMode = "release",
            EndDate = cursorDate,
            SessionId = "session-abc",
        }, default);

        result.Should().BeOfType<OkObjectResult>();
        capturedArgs.Should().NotBeNull();
        GetArg(capturedArgs!, "session_id").Should().Be("session-abc");
        GetArg(capturedArgs!, "date_from").Should().BeNull();
        GetArg(capturedArgs!, "date_to").Should().Be("2026-12-12 10:15:30");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("session-abc")]
    public async Task Should_Reject_When_Both_StartDate_And_EndDate_Are_Provided(string? sessionId)
    {
        var controller = CreateController();

        var result = await controller.HistoricalSessions(new QueryParams
        {
            AppId = AppId,
            BuildMode = "release",
            StartDate = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc),
            EndDate = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc),
            SessionId = sessionId,
        }, default);

        var badRequest = result.Should().BeOfType<BadRequestObjectResult>().Subject;
        var problem = badRequest.Value.Should().BeOfType<ValidationProblemDetails>().Subject;
        problem.Status.Should().Be(StatusCodes.Status400BadRequest);
        problem.Errors.Should().ContainKey(nameof(QueryParams.EndDate));

        _queryClient.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(true, "")]
    [InlineData(true, "   ")]
    [InlineData(false, null)]
    [InlineData(false, "")]
    [InlineData(false, "   ")]
    public async Task Should_Reject_Cursor_Date_Without_SessionId(bool useStartDate, string? sessionId)
    {
        var controller = CreateController();
        var cursorDate = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);

        var result = await controller.HistoricalSessions(new QueryParams
        {
            AppId = AppId,
            BuildMode = "release",
            StartDate = useStartDate ? cursorDate : null,
            EndDate = useStartDate ? null : cursorDate,
            SessionId = sessionId,
        }, default);

        var badRequest = result.Should().BeOfType<BadRequestObjectResult>().Subject;
        var problem = badRequest.Value.Should().BeOfType<ValidationProblemDetails>().Subject;
        problem.Status.Should().Be(StatusCodes.Status400BadRequest);
        problem.Errors.Should().ContainKey(nameof(QueryParams.SessionId));

        _queryClient.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Should_Reject_SessionId_Without_Cursor_Date()
    {
        var controller = CreateController();

        var result = await controller.HistoricalSessions(new QueryParams
        {
            AppId = AppId,
            BuildMode = "release",
            SessionId = "session-abc",
        }, default);

        var badRequest = result.Should().BeOfType<BadRequestObjectResult>().Subject;
        var problem = badRequest.Value.Should().BeOfType<ValidationProblemDetails>().Subject;
        problem.Status.Should().Be(StatusCodes.Status400BadRequest);
        problem.Errors.Should().ContainKey(nameof(QueryParams.SessionId));

        _queryClient.VerifyNoOtherCalls();
    }

    private StatsController CreateController() =>
        new(_queryClient.Object, (GeoIPClient)RuntimeHelpers.GetUninitializedObject(typeof(CloudGeoClient)))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

    private static object? GetArg(object args, string propertyName) =>
        args.GetType().GetProperty(propertyName)!.GetValue(args);
}
