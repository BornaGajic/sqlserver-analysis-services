using Microsoft.AnalysisServices;
using AwesomeAssertions;
using SqlServerAnalysisServices.Service;
using Xunit;

namespace SqlServerAnalysisServices.Test;

public class AnalysisTransientFaultHandlingTests
{
    private const int MemoryLimitExceeded = -1052901373;
    private const int QueryError = -1053163516;

    [Theory]
    [InlineData(QueryError)]
    [InlineData(-1055391722)] // discover permission refused
    [InlineData(0)]
    public void T01_ServerErrorWithOtherCode_IsNotTransient(int errorCode)
    {
        AnalysisTransientFaultHandling.IsTransient(AdomdExceptions.ErrorResponse(errorCode)).Should().BeFalse();
    }

    [Fact]
    public void T02_RetryableCodeFollowedByAnotherError_IsTransient()
    {
        AnalysisTransientFaultHandling.IsTransient(AdomdExceptions.ErrorResponse(MemoryLimitExceeded, QueryError)).Should().BeTrue();
    }

    [Theory]
    [InlineData(ConnectionExceptionCause.Unspecified)]
    [InlineData(ConnectionExceptionCause.ServerHasMoved)]
    [InlineData(ConnectionExceptionCause.TransportProtocolError)]
    [InlineData(ConnectionExceptionCause.ServerNotReady)]
    [InlineData(ConnectionExceptionCause.DatabaseNotFound)]
    public void T03_ConnectionFailure_IsTransient(ConnectionExceptionCause cause)
    {
        AnalysisTransientFaultHandling.IsTransient(AdomdExceptions.Connection(cause)).Should().BeTrue();
    }

    [Theory]
    [InlineData(ConnectionExceptionCause.AuthenticationFailed)]
    [InlineData(ConnectionExceptionCause.WorkspaceNotFound)]
    public void T04_ConnectionFailureFromConfiguration_IsNotTransient(ConnectionExceptionCause cause)
    {
        AnalysisTransientFaultHandling.IsTransient(AdomdExceptions.Connection(cause)).Should().BeFalse();
    }

    [Fact]
    public void T05_TransientFailureWrappedInAnother_IsTransient()
    {
        var wrapped = new InvalidOperationException("Refresh failed.", AdomdExceptions.Connection(ConnectionExceptionCause.ServerHasMoved));

        AnalysisTransientFaultHandling.IsTransient(wrapped).Should().BeTrue();
    }

    [Fact]
    public void T06_FailureFromOutsideTheClient_IsNotTransient()
    {
        AnalysisTransientFaultHandling.IsTransient(new InvalidOperationException("Refresh failed.", new TimeoutException())).Should().BeFalse();
    }

    [Fact]
    public void T07_WrappedServerErrors_ErrorCodesListsEveryCodeInOrder()
    {
        var wrapped = new InvalidOperationException("Refresh failed.", AdomdExceptions.ErrorResponse(QueryError, MemoryLimitExceeded));

        AnalysisTransientFaultHandling.ErrorCodes(wrapped).Should().Equal(QueryError, MemoryLimitExceeded);
    }

    [Fact]
    public void T08_FailureFromOutsideTheClient_HasNoErrorCodesOrConnectionCause()
    {
        var failure = new InvalidOperationException("Refresh failed.");

        AnalysisTransientFaultHandling.ErrorCodes(failure).Should().BeEmpty();
        AnalysisTransientFaultHandling.ConnectionCause(failure).Should().BeNull();
    }

    [Fact]
    public void T09_WrappedConnectionFailure_ConnectionCauseIsTheClientsCause()
    {
        var wrapped = new InvalidOperationException("Refresh failed.", AdomdExceptions.Connection(ConnectionExceptionCause.ServerHasMoved));

        AnalysisTransientFaultHandling.ConnectionCause(wrapped).Should().Be(ConnectionExceptionCause.ServerHasMoved);
    }

    [Theory]
    [InlineData(MemoryLimitExceeded)]
    [InlineData(-1055653812)] // database not there while it loads
    [InlineData(-1052311476)] // routed to wrong node
    public void T10_ServerErrorWithRetryableCode_IsTransient(int errorCode)
    {
        AnalysisTransientFaultHandling.IsTransient(AdomdExceptions.ErrorResponse(errorCode)).Should().BeTrue();
    }
}
