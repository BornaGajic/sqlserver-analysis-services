namespace SqlServerAnalysisServices.Model;

/// <summary>
/// Azure refused this deployment's identity an operation on the analysis server, such as resuming a
/// capacity it may only read. The server itself is fine; it has to be managed from somewhere else.
/// </summary>
public class AnalysisServerNotAllowedException(string message, Exception innerException)
    : InvalidOperationException(message, innerException);
