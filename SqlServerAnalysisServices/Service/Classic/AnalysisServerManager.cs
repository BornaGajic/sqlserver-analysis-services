using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;

using Azure;
using Azure.ResourceManager;
using Azure.ResourceManager.Analysis;
using Azure.ResourceManager.Analysis.Models;
using System.Runtime.Caching;

namespace SqlServerAnalysisServices.Service;

/// <summary>
/// Azure Resource Manager integration for the Azure Analysis Services server behind the connection:
/// reading its details, resuming, suspending and scaling it. A local instance has no such resource,
/// which is what <see cref="IsManageable"/> reports.
/// </summary>
public class AnalysisServerManager : IAnalysisServerManager
{
    internal const string NotManageableMessage = "The Azure Analysis Services server cannot be managed: the subscription or resource group is not configured.";
    private static readonly MemoryCache _memoryCache = new MemoryCache(nameof(AnalysisServerManager));
    private readonly string _serverDataCacheKey;
    private readonly SsasConnection _ssasConnection;

    public AnalysisServerManager(SsasConnection ssasConnection)
    {
        _ssasConnection = ssasConnection;

        // The cache is shared, so the key names the server: managers for different servers never answer with each
        // other's state, and managers for the same one share it.
        _serverDataCacheKey = $"server-data:{ssasConnection.DataSource}";

        ServerResource = new Lazy<AnalysisServerResource>(() =>
        {
            var armClient = new ArmClient(_ssasConnection.GetAzureSsasTokenCredential());

            // The server name is the last segment of the data source.
            var serverName = _ssasConnection.DataSource[(_ssasConnection.DataSource.LastIndexOf('/') + 1)..];

            var resourceId = AnalysisServerResource.CreateResourceIdentifier(
                _ssasConnection.AzureResource.SubscriptionId,
                _ssasConnection.AzureResource.ResourceGroupName,
                serverName
            );

            return armClient.GetAnalysisServerResource(resourceId);
        });
    }

    /// <summary>
    /// The server name comes from the data source, so only the subscription and resource group that
    /// host it have to be configured.
    /// </summary>
    public virtual bool IsManageable =>
        !string.IsNullOrWhiteSpace(_ssasConnection.AzureResource?.SubscriptionId)
        && !string.IsNullOrWhiteSpace(_ssasConnection.AzureResource?.ResourceGroupName);

    internal string ServerDataCacheKey => _serverDataCacheKey;

    protected Lazy<AnalysisServerResource> ServerResource { get; }

    /// <summary>
    /// Nothing to do: an Analysis Services server is not resumed on the way into a connection, so a
    /// read never starts a server somebody paused.
    /// </summary>
    public void EnsureAvailable(CancellationToken cancellationToken = default)
    {
    }

    public virtual SsasServer GetServer(CancellationToken cancellationToken = default)
    {
        EnsureManageable();

        return _memoryCache.GetOrAdd(
            _serverDataCacheKey,
            GetServerCore,
            absoluteExpirationFromNow: TimeSpan.FromMinutes(10)
        );

        SsasServer GetServerCore() => Map(GetServerData(cancellationToken));
    }

    public virtual async ValueTask<SsasServer> GetServerAsync(CancellationToken cancellationToken = default)
    {
        EnsureManageable();

        return await _memoryCache.GetOrAddAsync(
            _serverDataCacheKey,
            GetServerCore,
            absoluteExpirationFromNow: TimeSpan.FromMinutes(10)
        );

        async ValueTask<SsasServer> GetServerCore() => Map(await GetServerDataAsync(cancellationToken));
    }

    public virtual bool IsActive(CancellationToken cancellationToken = default)
        => IsManageable && GetServer(cancellationToken).IsOnline;

    public virtual async ValueTask<bool> IsActiveAsync(CancellationToken cancellationToken = default)
        => IsManageable && (await GetServerAsync(cancellationToken)).IsOnline;

    public virtual Task<bool> PauseAsync(Func<Task> onStarted = null, CancellationToken cancellationToken = default)
        => RunAsync(onStarted, SuspendServerAsync, cancellationToken);

    /// <summary>
    /// An Analysis Services server accepts a SKU change while running, so <paramref name="withShutdown"/>
    /// has nothing to do here.
    /// </summary>
    public virtual Task<bool> ScaleAsync(
        string skuTier,
        bool withShutdown,
        Func<Task> onStarted = null,
        CancellationToken cancellationToken = default)
    {
        EnsureTier(skuTier);

        var patch = new AnalysisServerPatch
        {
            Sku = new AnalysisResourceSku(skuTier)
        };

        return RunAsync(onStarted, (waitUntil, ct) => UpdateServerAsync(waitUntil, patch, ct), cancellationToken);
    }

    public virtual bool Start(Action onStarted = null, CancellationToken cancellationToken = default)
        => Run(onStarted, ResumeServer, cancellationToken);

    public virtual Task<bool> StartAsync(Func<Task> onStarted = null, CancellationToken cancellationToken = default)
        => RunAsync(onStarted, ResumeServerAsync, cancellationToken);

    protected virtual AnalysisServerData GetServerData(CancellationToken cancellationToken)
        => ServerResource.Value.Get(cancellationToken).Value.Data;

    protected virtual async Task<AnalysisServerData> GetServerDataAsync(CancellationToken cancellationToken)
        => (await ServerResource.Value.GetAsync(cancellationToken)).Value.Data;

    protected virtual Operation ResumeServer(WaitUntil waitUntil, CancellationToken cancellationToken)
        => ServerResource.Value.Resume(waitUntil, cancellationToken);

    protected virtual async Task<Operation> ResumeServerAsync(WaitUntil waitUntil, CancellationToken cancellationToken)
        => await ServerResource.Value.ResumeAsync(waitUntil, cancellationToken);

    protected virtual async Task<Operation> SuspendServerAsync(WaitUntil waitUntil, CancellationToken cancellationToken)
        => await ServerResource.Value.SuspendAsync(waitUntil, cancellationToken);

    protected virtual async Task<Operation> UpdateServerAsync(
        WaitUntil waitUntil,
        AnalysisServerPatch patch,
        CancellationToken cancellationToken
    ) => await ServerResource.Value.UpdateAsync(waitUntil, patch, cancellationToken);

    private static void EnsureTier(string skuTier)
    {
        if (string.IsNullOrWhiteSpace(skuTier))
        {
            throw new ArgumentException("A target tier (SKU) must be provided to scale the server.", nameof(skuTier));
        }
    }

    /// <summary>
    /// Azure Analysis Services calls a running server "Succeeded". Everything that reads a state
    /// speaks one vocabulary, and in that one it is "Active".
    /// Every other state Analysis Services reports is already named the same way.
    /// </summary>
    private static string MapState(AnalysisState? state) => state?.ToString() switch
    {
        "Succeeded" => AnalysisServerState.Active,
        var other => other
    };

    private static SsasServer Map(AnalysisServerData serverData) => new()
    {
        Name = serverData.Name,
        FullName = serverData.ServerFullName,
        Location = serverData.Location,
        Tier = $"{serverData.AnalysisSku?.Tier} {serverData.AnalysisSku?.Name} ({serverData.AnalysisSku?.Capacity} instance)".Trim(),
        Sku = serverData.AnalysisSku?.Name,
        State = MapState(serverData.State),
        Created = serverData.SystemData?.CreatedOn?.UtcDateTime ?? DateTime.MinValue,
        CreatedBy = serverData.SystemData?.CreatedBy,
        LastModified = serverData.SystemData?.LastModifiedOn?.UtcDateTime ?? DateTime.MinValue,
        LastModifiedBy = serverData.SystemData?.LastModifiedBy,
        Administrators = serverData.AsAdministratorIdentities
    };

    private void EnsureManageable()
    {
        if (!IsManageable)
        {
            throw new InvalidOperationException(NotManageableMessage);
        }
    }

    // Each operation is awaited to completion, so the caller is told what happened rather than that the
    // request was accepted. onStarted runs first, for a caller reporting progress meanwhile.
    private bool Run(Action onStarted, Func<WaitUntil, CancellationToken, Operation> operation, CancellationToken cancellationToken)
    {
        EnsureManageable();

        onStarted?.Invoke();

        try
        {
            return operation(WaitUntil.Completed, cancellationToken).HasCompleted;
        }
        finally
        {
            _memoryCache.Remove(_serverDataCacheKey);
        }
    }

    private async Task<bool> RunAsync(
        Func<Task> onStarted,
        Func<WaitUntil, CancellationToken, Task<Operation>> operation,
        CancellationToken cancellationToken
    )
    {
        EnsureManageable();

        if (onStarted is not null)
        {
            await onStarted().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        try
        {
            var result = await operation(WaitUntil.Completed, cancellationToken);
            return result.HasCompleted;
        }
        finally
        {
            _memoryCache.Remove(_serverDataCacheKey);
        }
    }
}
