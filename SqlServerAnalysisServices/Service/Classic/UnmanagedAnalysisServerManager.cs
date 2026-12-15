using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;

namespace SqlServerAnalysisServices.Service;

/// <summary>
/// The manager for a server this application does not run: a SQL Server Analysis Services instance,
/// wherever it is hosted. It can be asked about itself over its own connection; it cannot be started,
/// paused or scaled, and <see cref="IsManageable"/> says so.
/// </summary>
/// <remarks>
/// Not a gap waiting to be filled. Such an instance is a Windows service and could in principle be
/// started, but only from the same host, only with elevation, and only on Windows - while the reason
/// pause and resume exist at all is billing, which an instance we do not host does not have.
/// </remarks>
public class UnmanagedAnalysisServerManager : IAnalysisServerManager
{
    private readonly SsasConnection _ssasConnection;

    public UnmanagedAnalysisServerManager(SsasConnection ssasConnection)
    {
        _ssasConnection = ssasConnection;
    }

    /// <summary>
    /// There is no resource to start, pause or scale. Whether the instance is *running* is a different
    /// question, and one <see cref="IsActive"/> can answer.
    /// </summary>
    public bool IsManageable => false;

    public void EnsureAvailable(CancellationToken cancellationToken = default)
    {
    }

    /// <summary>
    /// Whether the instance is up, which it answers by connecting. There is no paused state to discover
    /// - an instance that is not running does not respond at all.
    /// </summary>
    public bool IsActive(CancellationToken cancellationToken = default)
        => _ssasConnection.GetConnectedServerDetails().IsOnline;

    public ValueTask<bool> IsActiveAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult(IsActive(cancellationToken));

    public ValueTask<SsasServer> GetServerAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromResult(_ssasConnection.GetConnectedServerDetails());

    public Task<bool> PauseAsync(Func<Task> onStarted = null, CancellationToken cancellationToken = default) => throw NotManaged();

    public Task<bool> ScaleAsync(string skuTier, bool withShutdown, Func<Task> onStarted = null, CancellationToken cancellationToken = default)
        => throw NotManaged();

    public bool Start(Action onStarted = null, CancellationToken cancellationToken = default) => throw NotManaged();

    public Task<bool> StartAsync(Func<Task> onStarted = null, CancellationToken cancellationToken = default) => throw NotManaged();

    // Reads answer; commands refuse. Callers reach these through AnalysisEngine, which asks
    // IsManageable first, so arriving here means something went around it and a quiet false would hide
    // that.
    private static NotSupportedException NotManaged() => new(
        $"There is no manageable server for {nameof(AnalysisServerType.SqlServerAnalysisServices)}. Check IsManageable first.");
}
