using System.Reflection;
using Microsoft.AnalysisServices;
using Microsoft.AnalysisServices.AdomdClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AwesomeAssertions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Service;
using SqlServerAnalysisServices.Settings;
using Xunit;

namespace SqlServerAnalysisServices.Test;

/// <summary>
/// A query whose first attempt fails in a way another attempt can fix runs once more, after a delay, on a connection of its own.
/// Each recorded event names the connection it happened to, in the order the engine opened them.
/// </summary>
public class AnalysisQueryRetryTests
{
    private static readonly DaxQuery SalesQuery = new()
    {
        Query = "EVALUATE Sales",
        Settings = new DaxQuerySettings { Database = "SalesModel" }
    };

    [Fact]
    public void T01_TransientFailure_RunsOnceMoreOnANewConnection()
    {
        var events = new List<string>();
        var logger = new TestLogger();
        var engine = new RecordingEngine(events, logger);
        var attempts = 0;

        var result = engine.RunQueryWithRetry(SalesQuery, _ => ++attempts == 1 ? throw MovedServer() : "rows", CancellationToken.None);

        result.Should().Be("rows");
        events.Should().Equal("open 1", "dispose 1", "delay", "open 2", "dispose 2");
        logger.Messages.Should().Contain(message => message.StartsWith("[Warning]"));
    }

    [Fact]
    public void T02_FailureAnotherAttemptCannotFix_IsNotRetried()
    {
        var events = new List<string>();
        var logger = new TestLogger();
        var engine = new RecordingEngine(events, logger);
        var authenticationFailure = AdomdExceptions.Connection(ConnectionExceptionCause.AuthenticationFailed);

        var querying = () => engine.RunQueryWithRetry<string>(SalesQuery, _ => throw authenticationFailure, CancellationToken.None);

        querying.Should().Throw<AdomdConnectionException>().Which.Should().BeSameAs(authenticationFailure);
        events.Should().Equal("open 1", "dispose 1");
        logger.Messages.Should().BeEmpty();
    }

    [Fact]
    public void T03_TransientFailureOnBothAttempts_ThrowsTheSecond()
    {
        var events = new List<string>();
        var engine = new RecordingEngine(events, new TestLogger());
        var secondFailure = MovedServer();
        var attempts = 0;

        var querying = () => engine.RunQueryWithRetry<string>(SalesQuery, _ => throw (++attempts == 1 ? MovedServer() : secondFailure), CancellationToken.None);

        querying.Should().Throw<TargetInvocationException>().Which.Should().BeSameAs(secondFailure);
        events.Should().Equal("open 1", "dispose 1", "delay", "open 2", "dispose 2");
    }

    [Fact]
    public void T04_TransientFailureAfterCancellation_IsNotRetried()
    {
        var events = new List<string>();
        var logger = new TestLogger();
        var engine = new RecordingEngine(events, logger);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var querying = () => engine.RunQueryWithRetry<string>(SalesQuery, _ => throw MovedServer(), cancellation.Token);

        querying.Should().Throw<TargetInvocationException>();
        events.Should().Equal("open 1", "dispose 1");
        logger.Messages.Should().BeEmpty();
    }

    [Fact]
    public void T05_CancellationDuringTheDelay_StopsBeforeTheSecondAttempt()
    {
        var events = new List<string>();
        using var cancellation = new CancellationTokenSource();
        var engine = new RecordingEngine(
            events,
            new TestLogger(),
            token =>
            {
                cancellation.Cancel();
                return Task.FromCanceled(token);
            }
        );

        var querying = () => engine.RunQueryWithRetry<string>(SalesQuery, _ => throw MovedServer(), cancellation.Token);

        querying.Should().Throw<OperationCanceledException>();
        events.Should().Equal("open 1", "dispose 1", "delay");
    }

    /// <summary>
    /// The second connection has nothing to connect to, so the query still fails; what matters is that it was attempted.
    /// </summary>
    [Fact]
    public void T06_QueryWhoseFirstConnectionFails_RunsOnANewConnection()
    {
        var events = new List<string>();
        var engine = new RecordingEngine(events, new TestLogger()) { FailsFirstConnection = true };

        var querying = () => engine.Query<object>(new DaxQuery { Query = "EVALUATE Sales" });

        querying.Should().Throw<Exception>();
        events.Should().Equal("open 1", "delay", "open 2", "dispose 2");
    }

    /// <inheritdoc cref="T06_QueryWhoseFirstConnectionFails_RunsOnANewConnection"/>
    [Fact]
    public void T07_ScalarWhoseFirstConnectionFails_RunsOnANewConnection()
    {
        var events = new List<string>();
        var engine = new RecordingEngine(events, new TestLogger()) { FailsFirstConnection = true };

        var querying = () => engine.Scalar<object>(SalesQuery);

        querying.Should().Throw<Exception>();
        events.Should().Equal("open 1", "delay", "open 2", "dispose 2");
    }

    /// <summary>
    /// A transient connection failure wrapped the way an HTTP-hosted caller reported one. Where the wrapper comes from is not known; the
    /// fault handling reads inner exceptions either way.
    /// </summary>
    private static TargetInvocationException MovedServer()
        => new(AdomdExceptions.Connection(ConnectionExceptionCause.ServerHasMoved));

    /// <summary>
    /// Hands out unopened connections, so nothing reaches a server, and records each one opened and disposed and each delay
    /// waited, completing the delay at once unless <paramref name="onDelay"/> says otherwise.
    /// </summary>
    private sealed class RecordingEngine(List<string> events, ILogger logger, Func<CancellationToken, Task>? onDelay = null)
        : AnalysisEngine(
            null!,
            null!,
            (_, _) => false,
            logger,
            (_, token) =>
            {
                events.Add("delay");
                return onDelay?.Invoke(token) ?? Task.CompletedTask;
            }
        )
    {
        /// <summary>The first connection fails as it is opened, before the query has one to run on.</summary>
        public bool FailsFirstConnection { get; init; }

        internal override AdomdConnection GetConnection(DaxQuerySettings? querySettings = null)
        {
            var number = events.Count(@event => @event.StartsWith("open")) + 1;

            if (FailsFirstConnection && number == 1)
            {
                events.Add("open 1");
                throw MovedServer();
            }

            var connection = new AdomdConnection();
            connection.Disposed += (_, _) => events.Add($"dispose {number}");
            events.Add($"open {number}");

            return connection;
        }
    }
}
