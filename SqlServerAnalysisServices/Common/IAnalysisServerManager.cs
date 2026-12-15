using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;

namespace SqlServerAnalysisServices.Common;

/// <summary>
/// The lifecycle of the server an <see cref="IAnalysisService"/> talks to - an Azure Analysis Services
/// server or a Fabric capacity. Implementations speak to Azure Resource Manager; everything they hand
/// back is one of our own models, so the provider SDK stays behind this boundary.
/// </summary>
/// <remarks>
/// <paramref name="onStarted"/> on the operations runs once the request has been accepted and before
/// it has completed, which is what lets a caller report "resuming" while the resource is still coming up.
/// </remarks>
public interface IAnalysisServerManager
{
    /// <summary>
    /// Whether there is a resource that can be read and controlled - it exists, and this deployment
    /// knows where it is and has an identity for it. Every operation below is only meaningful when this
    /// is true. False for an instance we do not host, which never has one.
    /// </summary>
    bool IsManageable { get; }

    /// <summary>
    /// Whether <paramref name="skuTier"/> is one this server could scale to. Blank is the usual answer
    /// of no: a caller that does not scale leaves its tier empty.
    /// </summary>
    bool IsSkuSupported(string skuTier) => !string.IsNullOrWhiteSpace(skuTier);

    /// <summary>
    /// Brings the server up if the provider requires it before a connection can be opened.
    /// </summary>
    void EnsureAvailable(CancellationToken cancellationToken = default);

    ValueTask<SsasServer> GetServerAsync(CancellationToken cancellationToken = default);

    bool IsActive(CancellationToken cancellationToken = default);

    ValueTask<bool> IsActiveAsync(CancellationToken cancellationToken = default);

    Task<bool> PauseAsync(Func<Task> onStarted = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Scales to <paramref name="skuTier"/>. <paramref name="withShutdown"/> asks for the SKU change to
    /// be applied while the server is stopped, for providers that reject it while running.
    /// </summary>
    Task<bool> ScaleAsync(string skuTier, bool withShutdown, Func<Task> onStarted = null, CancellationToken cancellationToken = default);

    bool Start(Action onStarted = null, CancellationToken cancellationToken = default);

    Task<bool> StartAsync(Func<Task> onStarted = null, CancellationToken cancellationToken = default);
}
