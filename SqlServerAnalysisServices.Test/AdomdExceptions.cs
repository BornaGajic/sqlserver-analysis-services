using System.Reflection;
using Microsoft.AnalysisServices;
using Microsoft.AnalysisServices.AdomdClient;

namespace SqlServerAnalysisServices.Test;

/// <summary>
/// Builds real ADOMD exceptions with a chosen connection cause or server error codes. Their constructors and the error
/// collection's <c>Add</c> are internal, so reflection is the only way to exercise those paths without a server that
/// actually fails.
/// </summary>
public static class AdomdExceptions
{
    public static AdomdConnectionException Connection(ConnectionExceptionCause cause)
    {
        var constructor = typeof(AdomdConnectionException).GetConstructor(
            BindingFlags.NonPublic | BindingFlags.Instance,
            [typeof(string), typeof(ConnectionExceptionCause?)]
        )!;

        return (AdomdConnectionException)constructor.Invoke([$"Simulated connection failure ({cause}).", cause]);
    }

    public static AdomdErrorResponseException ErrorResponse(params int[] errorCodes)
    {
        var exception = (AdomdErrorResponseException)Activator.CreateInstance(typeof(AdomdErrorResponseException), nonPublic: true)!;
        var errorConstructor = typeof(AdomdError).GetConstructor(
            BindingFlags.NonPublic | BindingFlags.Instance,
            [typeof(int), typeof(string), typeof(string), typeof(string)]
        )!;
        var add = typeof(AdomdErrorCollection).GetMethod("Add", BindingFlags.NonPublic | BindingFlags.Instance)!;

        foreach (var errorCode in errorCodes)
            add.Invoke(exception.Errors, [errorConstructor.Invoke([errorCode, "test-server", $"Simulated server error {errorCode}.", string.Empty])]);

        return exception;
    }
}
