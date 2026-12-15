namespace SqlServerAnalysisServices.Model;

/// <summary>
/// The states <see cref="SsasServer.State"/> reports, whichever provider is behind it. These are the
/// Fabric resource states; Azure Analysis Services names all of them the same way bar one, and that one
/// is mapped on the way out - see <c>AnalysisServerManager</c>.
/// </summary>
public static class AnalysisServerState
{
    public const string Active = "Active";
    public const string Deleting = "Deleting";
    public const string Failed = "Failed";
    public const string Pausing = "Pausing";
    public const string Paused = "Paused";
    public const string Preparing = "Preparing";
    public const string Provisioning = "Provisioning";
    public const string Resuming = "Resuming";
    public const string Scaling = "Scaling";
    public const string Suspended = "Suspended";
    public const string Suspending = "Suspending";
    public const string Updating = "Updating";

    /// <summary>
    /// Not one of the provider's states: what a server with no managed resource behind it reports when
    /// it cannot even be connected to.
    /// </summary>
    public const string Unknown = "Unknown";
}
