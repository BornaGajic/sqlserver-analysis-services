using Microsoft.AnalysisServices;
using Microsoft.AnalysisServices.AdomdClient;

namespace SqlServerAnalysisServices.Service;

/// <summary>
/// Reads a failure from an analysis server: whether running the same command again can fix it, and the codes and cause it
/// carries.
/// </summary>
public static class AnalysisTransientFaultHandling
{
    // The client reads the server's unsigned error code into a signed int, so each code is listed in that form, after its hex.
    // Taken from the engine's own logs (workspace monitoring `StatusCode`); Microsoft publishes no list.
    private static readonly HashSet<int> TransientErrorCodes =
    [
        // Analysis Services error code: 0xC13E0003
        // Resource Governance: This operation was canceled because there wasn't enough memory to finish running it. Either reduce
        // the memory footprint of your dataset by doing things such as limiting the amount of imported data, or if using Power BI
        // Premium, increase the memory of the Premium capacity where this dataset is hosted. More details: consumed memory %d MB,
        // memory limit %d MB, database size before command execution %d MB.
        // Seen when memory held by something else pushed the command over; that memory can be freed by the next attempt.
        // 0xC11C0006 (-1055129594) carries the same message but is left off: where it was seen the command itself was too large,
        // so another attempt would fail the same way.
        -1052901373,
        // Analysis Services error code: 0xC114004C
        // Either the database '%ls' does not exist, or you do not have permissions to access it.
        // A model answers this for a few minutes while it is still loading after its capacity starts.
        -1055653812,
        // Analysis Services error code: 0xC147004C
        // Request for database '%ls' was routed to wrong node by the Power BI request router. This is usually caused by
        // intermittent issues. Please try again.
        // The client resubmits it on its own; one that still reaches us is transient by the server's own account.
        -1052311476
    ];

    // Connection failures that name the cause as configuration: the credential, the workspace or the model's name.
    // DatabaseNotFound is left out: a model that is still loading after its capacity starts can be missing for a while.
    private static readonly HashSet<ConnectionExceptionCause> ConfigurationConnectionCauses =
    [
        ConnectionExceptionCause.AuthenticationFailed,
        ConnectionExceptionCause.DatabaseNameDuplicated,
        ConnectionExceptionCause.LinkReferenceResolutionFailed,
        ConnectionExceptionCause.WorkspaceNameDuplicated,
        ConnectionExceptionCause.WorkspaceNotFound,
        ConnectionExceptionCause.XmlaEndpointDisabled
    ];

    /// <summary>The cause the client gave for the first connection failure in the exception's chain, if there is one.</summary>
    public static ConnectionExceptionCause? ConnectionCause(Exception exception) =>
        Chain(exception).OfType<AdomdConnectionException>().Select(failure => (ConnectionExceptionCause?)failure.ExceptionCause).FirstOrDefault();

    /// <summary>Every server error code in the exception's chain, in the order the server listed them.</summary>
    public static IReadOnlyList<int> ErrorCodes(Exception exception) =>
        Chain(exception)
            .OfType<AdomdErrorResponseException>()
            .SelectMany(errorResponse => errorResponse.Errors.Cast<AdomdError>())
            .Select(error => error.ErrorCode)
            .ToList();

    public static bool IsTransient(Exception exception) => Chain(exception).Any(IsTransientFault);

    private static IEnumerable<Exception> Chain(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            yield return current;
    }

    // Every error is checked, not only the last one the exception's own ErrorCode reports: a failed command can list
    // follow-on errors after the one that caused it.
    private static bool IsTransientFault(Exception exception) => exception switch
    {
        AdomdConnectionException connectionFailure => !ConfigurationConnectionCauses.Contains(connectionFailure.ExceptionCause),
        AdomdErrorResponseException errorResponse => errorResponse.Errors.Cast<AdomdError>().Any(error => TransientErrorCodes.Contains(error.ErrorCode)),
        _ => false
    };
}
