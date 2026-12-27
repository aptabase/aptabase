using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Aptabase.UnitTests.Features.Ingestion;

public class ClientIpHeaderMonitorTests
{
    private class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 26, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private class LogSpy : ILogger<ClientIpHeaderMonitor>
    {
        public readonly List<(LogLevel Level, string Message)> Entries = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    [Fact]
    public void LogsTheFirstProblemAtOnceAndThenOncePerIntervalWithACount()
    {
        var (log, clock) = (new LogSpy(), new Clock());
        var monitor = new ClientIpHeaderMonitor(log, clock);

        for (var i = 0; i < 5; i++)
            monitor.Report("X-Real-IP", "missing");

        log.Entries.Should().ContainSingle();
        log.Entries[0].Level.Should().Be(LogLevel.Error);
        log.Entries[0].Message.Should().Contain("X-Real-IP is missing").And.Contain(" 1 lookups");

        clock.Now += ClientIpHeaderMonitor.Interval;
        monitor.Report("X-Real-IP", "missing");

        log.Entries.Should().HaveCount(2);
        log.Entries[1].Message.Should().Contain(" 5 lookups");
    }
}
