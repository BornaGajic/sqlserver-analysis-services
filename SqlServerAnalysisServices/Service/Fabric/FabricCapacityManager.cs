using System.Net;
using Azure.ResourceManager;
using Azure;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;
using System.Runtime.Caching;
using Azure.ResourceManager.Fabric;
using Azure.ResourceManager.Fabric.Models;
using Nito.AsyncEx;
using SqlServerAnalysisServices.Extensions;

namespace SqlServerAnalysisServices.Service;

/// <summary>
/// Azure Resource Manager integration for the Fabric capacity behind the connection: reading its
/// details, resuming, suspending and scaling it.
/// </summary>
public class FabricCapacityManager : IAnalysisServerManager
{
    internal const string NotManageableMessage = "The Fabric capacity cannot be managed: its resource or the identity to reach it is not configured.";
    private static readonly MemoryCache _memoryCache = new MemoryCache(nameof(FabricCapacityManager));
    private readonly string _capacityCacheKey;
    private readonly AzureResource _azureResource;
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    /// <summary>
    /// Takes the connection rather than the settings: the capacity's coordinates and the identity that
    /// reaches it are what the connection already carries.
    /// </summary>
    public FabricCapacityManager(SsasConnection ssasConnection)
    {
        _azureResource = ssasConnection.AzureResource ?? new AzureResource();

        // The cache is shared, so the key names the capacity: managers for different capacities never answer with each
        // other's state, and managers for the same one share it.
        _capacityCacheKey = $"capacity-data:{_azureResource.SubscriptionId}/{_azureResource.ResourceGroupName}/{_azureResource.ResourceName}";

        FabricResource = new Lazy<FabricCapacityResource>(() =>
        {
            var armClient = new ArmClient(ssasConnection.GetAzureSsasTokenCredential());

            var resourceId = FabricCapacityResource.CreateResourceIdentifier(
                _azureResource.SubscriptionId,
                _azureResource.ResourceGroupName,
                _azureResource.ResourceName
            );

            return armClient.GetFabricCapacityResource(resourceId);
        });
    }

    public virtual bool IsManageable => IsManageableAzureResource(_azureResource);
    internal string CapacityCacheKey => _capacityCacheKey;
    private Lazy<FabricCapacityResource> FabricResource { get; }

    /// <summary>
    /// Fabric capacity SKUs are the F series - F2 through F2048. Checking the prefix catches the tier
    /// of another provider pasted across environments, which would otherwise fail at Azure with a much
    /// less obvious message.
    /// </summary>
    public virtual bool IsSkuSupported(string skuTier)
        => !string.IsNullOrWhiteSpace(skuTier) && skuTier.StartsWith('F');

    /// <summary>
    /// A suspended capacity answers nothing, so it is resumed before the connection that is about to
    /// be opened against it.
    /// </summary>
    public void EnsureAvailable(CancellationToken cancellationToken = default)
    {
        if (!IsManageable || IsActive(cancellationToken))
        {
            return;
        }

        Start(cancellationToken: cancellationToken);
    }

    public virtual FabricCapacityData GetCapacityData(CancellationToken cancellation = default)
    {
        EnsureManageable();

        return _memoryCache.GetOrAdd(
            _capacityCacheKey,
            GetServerDetailsCore,
            absoluteExpirationFromNow: TimeSpan.FromMinutes(10)
        );

        FabricCapacityData GetServerDetailsCore()
        {
            var response = FabricResource.Value.Get(cancellation);
            return response.Value.Data;
        }
    }

    public virtual async ValueTask<FabricCapacityData> GetCapacityDataAsync(CancellationToken cancellation = default)
    {
        EnsureManageable();

        return await _memoryCache.GetOrAddAsync(
            _capacityCacheKey,
            GetServerDetailsCore,
            absoluteExpirationFromNow: TimeSpan.FromMinutes(10)
        );

        async ValueTask<FabricCapacityData> GetServerDetailsCore()
        {
            var response = await FabricResource.Value.GetAsync(cancellation);
            return response.Value.Data;
        }
    }

    public virtual async ValueTask<SsasServer> GetServerAsync(CancellationToken cancellationToken = default)
    {
        var capacity = await GetCapacityDataAsync(cancellationToken);

        return new SsasServer
        {
            Name = capacity.Name,
            FullName = capacity.Id?.ToString() ?? capacity.Name,
            Location = capacity.Location.ToString(),
            Tier = $"{capacity.Sku?.Tier} {capacity.Sku?.Name}".Trim(),
            Sku = capacity.Sku?.Name,
            State = capacity.Properties?.State?.ToString(),
            Created = capacity.SystemData?.CreatedOn?.UtcDateTime ?? DateTime.MinValue,
            CreatedBy = capacity.SystemData?.CreatedBy,
            LastModified = capacity.SystemData?.LastModifiedOn?.UtcDateTime ?? DateTime.MinValue,
            LastModifiedBy = capacity.SystemData?.LastModifiedBy,
            Administrators = capacity.Properties?.AdministrationMembers
        };
    }

    public virtual bool IsActive(CancellationToken cancellationToken = default)
        => IsManageable && IsCapacityInState(FabricResourceState.Active, cancellationToken);

    public virtual async ValueTask<bool> IsActiveAsync(CancellationToken cancellationToken = default)
        => IsManageable && await IsCapacityInStateAsync(FabricResourceState.Active, cancellationToken);

    public virtual async Task<bool> PauseAsync(
        Func<Task> onStarted = null,
        CancellationToken cancellationToken = default)
    {
        EnsureManageable();

        return await StartOperationAsync(
            FabricCapacityAction.Pause,
            ct => IsCapacityInStateAsync(FabricResourceState.Suspended, ct),
            SuspendCapacityAsync,
            onStarted,
            cancellationToken
        );
    }

    public virtual async Task<bool> ScaleAsync(
        string skuTier,
        bool withShutdown = false,
        Func<Task> onStarted = null,
        CancellationToken cancellationToken = default)
    {
        EnsureManageable();
        EnsureTier(skuTier);

        var patch = new FabricCapacityPatch
        {
            Sku = new FabricSku(skuTier, FabricSkuTier.Fabric)
        };

        // A shutdown scale drives its own suspend/resume steps to completion, so it ignores the caller's waitUntil.
        Func<WaitUntil, CancellationToken, Task<ArmOperation<FabricCapacityResource>>> scale = withShutdown
            ? (_, ct) => ScaleWithShutdownAsync(patch, ct)
            : (waitUntil, ct) => UpdateCapacityAsync(waitUntil, patch, ct);

        return await StartOperationAsync(
            FabricCapacityAction.Scale,
            ct => IsCapacityAtTierAsync(skuTier, ct),
            scale,
            onStarted,
            cancellationToken
        );
    }

    public virtual bool Start(
        Action onStarted = null,
        CancellationToken cancellationToken = default
    )
    {
        EnsureManageable();

        return StartOperation(
            FabricCapacityAction.Resume,
            ct => IsCapacityInState(FabricResourceState.Active, ct),
            ResumeCapacity,
            onStarted,
            cancellationToken
        );
    }

    public virtual async Task<bool> StartAsync(
        Func<Task> onStarted = null,
        CancellationToken cancellationToken = default)
    {
        EnsureManageable();

        return await StartOperationAsync(
            FabricCapacityAction.Resume,
            ct => IsCapacityInStateAsync(FabricResourceState.Active, ct),
            ResumeCapacityAsync,
            onStarted,
            cancellationToken
        );
    }

    protected virtual ArmOperation ResumeCapacity(WaitUntil waitUntil, CancellationToken cancellationToken)
        => FabricResource.Value.Resume(waitUntil, cancellationToken);

    protected virtual Task<ArmOperation> ResumeCapacityAsync(WaitUntil waitUntil, CancellationToken cancellationToken)
        => FabricResource.Value.ResumeAsync(waitUntil, cancellationToken);

    protected virtual Task<ArmOperation> SuspendCapacityAsync(WaitUntil waitUntil, CancellationToken cancellationToken)
        => FabricResource.Value.SuspendAsync(waitUntil, cancellationToken);

    protected virtual Task<ArmOperation<FabricCapacityResource>> UpdateCapacityAsync(
        WaitUntil waitUntil,
        FabricCapacityPatch patch,
        CancellationToken cancellationToken
    ) => FabricResource.Value.UpdateAsync(waitUntil, patch, cancellationToken);

    // Azure answers an identity without rights on the capacity with a raw authorization error naming its object id and scope.
    private AnalysisServerNotAllowedException NotAllowed(FabricCapacityAction action, RequestFailedException exception)
        => new(
            $"This environment is not allowed to {action.ToString().ToLowerInvariant()} the Fabric capacity '{_azureResource.ResourceName}', so that has to be done where the capacity is managed.",
            exception
        );

    private static void EnsureTier(string skuTier)
    {
        if (string.IsNullOrWhiteSpace(skuTier))
        {
            throw new ArgumentException("A target tier (SKU) must be provided to scale the capacity.", nameof(skuTier));
        }
    }

    // Manageable when the resource coordinates are present and it can authenticate via a client secret or a managed identity.
    private static bool IsManageableAzureResource(AzureResource azure) =>
        azure.IsValidResource() && (azure.IsValidClient() || azure.IsValidManagedIdentity());

    private void EnsureManageable()
    {
        if (!IsManageable)
        {
            throw new InvalidOperationException(NotManageableMessage);
        }
    }

    private async ValueTask<bool> IsCapacityAtTierAsync(string skuTier, CancellationToken cancellationToken = default)
    {
        var serverData = await GetCapacityDataAsync(cancellationToken);
        return string.Equals(serverData.Sku?.Name, skuTier, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsCapacityInState(FabricResourceState state, CancellationToken cancellationToken = default)
    {
        var serverData = GetCapacityData(cancellationToken);
        return serverData.Properties.State == state;
    }

    private async ValueTask<bool> IsCapacityInStateAsync(FabricResourceState state, CancellationToken cancellationToken = default)
    {
        var serverData = await GetCapacityDataAsync(cancellationToken);
        return serverData.Properties.State == state;
    }

    // Some capacities reject a SKU change while running, so each step of the pause/scale/resume sequence is awaited to completion.
    private async Task<ArmOperation<FabricCapacityResource>> ScaleWithShutdownAsync(
        FabricCapacityPatch patch,
        CancellationToken cancellationToken
    )
    {
        // Only a running capacity gets resumed afterwards; one that is paused (or pausing) stays that way rather than billing on.
        var pause = await IsCapacityInStateAsync(FabricResourceState.Active, cancellationToken);
        var paused = false;

        try
        {
            if (pause)
            {
                await SuspendCapacityAsync(WaitUntil.Completed, cancellationToken);
                paused = true;
            }

            return await UpdateCapacityAsync(WaitUntil.Completed, patch, cancellationToken);
        }
        finally
        {
            // Never skip the resume because the caller cancelled — the capacity was running before we paused it.
            if (paused)
            {
                await ResumeCapacityAsync(WaitUntil.Completed, CancellationToken.None);
            }

            // A failed scale never reaches the caller's cache invalidation, so the state this sequence changed is dropped here.
            _memoryCache.Remove(_capacityCacheKey);
        }
    }

    private bool StartOperation<TOperation>(
        FabricCapacityAction action,
        Func<CancellationToken, bool> isAlreadySatisfied,
        Func<WaitUntil, CancellationToken, TOperation> operation,
        Action onStarted = null,
        CancellationToken cancellationToken = default
    ) where TOperation : Operation
    {
        EnsureManageable();

        if (isAlreadySatisfied(cancellationToken))
        {
            return true;
        }

        using (_semaphore.Lock(cancellationToken))
        {
            if (isAlreadySatisfied(cancellationToken))
            {
                return true;
            }

            TOperation result;

            try
            {
                result = operation(WaitUntil.Started, cancellationToken);
            }
            catch (RequestFailedException exception) when (exception.Status == (int)HttpStatusCode.Forbidden)
            {
                throw NotAllowed(action, exception);
            }

            _memoryCache.Remove(_capacityCacheKey);

            if (onStarted is not null)
            {
                onStarted();
            }

            result.WaitForCompletionResponse(TimeSpan.FromSeconds(5), cancellationToken);
            _memoryCache.Remove(_capacityCacheKey);

            return result.HasCompleted;
        }
    }

    private async Task<bool> StartOperationAsync<TOperation>(
        FabricCapacityAction action,
        Func<CancellationToken, ValueTask<bool>> isAlreadySatisfied,
        Func<WaitUntil, CancellationToken, Task<TOperation>> operation,
        Func<Task> onStarted = null,
        CancellationToken cancellationToken = default
    ) where TOperation : Operation
    {
        EnsureManageable();

        if (await isAlreadySatisfied(cancellationToken))
        {
            return true;
        }

        using (await _semaphore.LockAsync(cancellationToken))
        {
            if (await isAlreadySatisfied(cancellationToken))
            {
                return true;
            }

            TOperation result;

            try
            {
                result = await operation(WaitUntil.Started, cancellationToken);
            }
            catch (RequestFailedException exception) when (exception.Status == (int)HttpStatusCode.Forbidden)
            {
                throw NotAllowed(action, exception);
            }

            _memoryCache.Remove(_capacityCacheKey);

            if (onStarted is not null)
            {
                await onStarted().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            await result.WaitForCompletionResponseAsync(TimeSpan.FromSeconds(5), cancellationToken);
            _memoryCache.Remove(_capacityCacheKey);

            return result.HasCompleted;
        }
    }
}