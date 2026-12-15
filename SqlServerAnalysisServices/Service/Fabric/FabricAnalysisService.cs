using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;

using Microsoft.Extensions.Logging;
using Microsoft.PowerBI.Api;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace SqlServerAnalysisServices.Service;

/// <summary>
/// A dataset's last-known refresh status, as reported by the Power BI Admin "Get Refreshables" API.
/// </summary>
public sealed record FabricRefreshStatus(string Name, string Status);

/// <summary>
/// A Fabric / Power BI Premium XMLA endpoint. Queries and TMSL work as they do anywhere else; what
/// differs is that the server's DMVs report nothing usable, so what is running is read from the
/// Power BI service, and the resource behind it is a capacity rather than a server.
/// </summary>
public class FabricAnalysisService : AnalysisService
{
    private const string PowerBiApiBaseUrl = "https://api.powerbi.com";

    private readonly SsasConnection _ssasConnection;

    public FabricAnalysisService(
        SsasConnection ssasConnection,
        IAnalysisServerManager server,
        ILogger<FabricAnalysisService> logger = null
    ) : base(ssasConnection, server, logger)
    {
        _ssasConnection = ssasConnection;
    }

    internal FabricAnalysisService(SsasConnection ssasConnection, IAnalysisServerManager server, AnalysisEngine engine)
        : base(server, engine)
    {
        _ssasConnection = ssasConnection;
    }

    /// <summary>
    /// Not supported here. Cancelling a refresh <em>this process started</em> needs nothing from this
    /// method: <see cref="AnalysisService.Process(string, CancellationToken)"/> registers the command's Cancel on the
    /// token it is handed, so cancelling that token cancels the XMLA command on its own session.
    /// That is the path to use here.
    /// </summary>
    /// <remarks>
    /// What cannot be done is cancelling a refresh somebody else started, discovered by SPID.
    /// DISCOVER_SESSIONS/DISCOVER_LOCKS do not reliably expose a real SPID here, so cancelling by one
    /// would hit an unrelated session. Cross-process cancellation would need a design change rather
    /// than a fix here: Power BI's "Cancel Refresh" REST API takes a refreshId, and refreshes issued
    /// via Process()/XMLA never produce one we hold - nothing correlates a refresh to an entry in
    /// refresh history. Switching the trigger to the Enhanced Refresh API would return a requestId a
    /// caller could keep and later DELETE, but only for refreshes it starts itself; a refresh
    /// triggered from outside stays uncancellable.
    /// </remarks>
    public override void CancelProcessing(string databaseName, CancellationToken cancellation = default)
        => throw new NotSupportedException(
            $"Cancelling processing for '{databaseName}' is not supported against a Fabric/Power BI Premium XMLA endpoint. " +
            "Refreshes triggered via Process()/XMLA must be cancelled using that call's own CancellationToken."
        );

    /// <summary>
    /// <c>$SYSTEM.DISCOVER_LOCKS</c> reports nothing meaningful against a Fabric/Power BI Premium XMLA
    /// endpoint, so processing state comes from the Power BI Admin "Get Refreshables" API instead.
    /// </summary>
    public override IEnumerable<SsasLock> GetSsasLocks(string databaseName = null, CancellationToken cancellation = default)
        => GetRefreshStatuses(cancellation)
            .Where(status => string.IsNullOrWhiteSpace(databaseName) || string.Equals(status.Name, databaseName, StringComparison.OrdinalIgnoreCase))
            .Where(IsRefreshInProgress)
            .Select(status => new SsasLock
            {
                LOCK_TYPE = SsasLockType.LOCK_WRITE,
                Session = new SsasSession { SESSION_CURRENT_DATABASE = status.Name }
            })
            .ToList();

    /// <summary>
    /// Queries the Power BI Admin "Get Refreshables" API for each dataset's last refresh status.
    /// Overridable so tests can substitute canned data instead of calling the live Power BI service.
    /// </summary>
    protected internal virtual IReadOnlyList<FabricRefreshStatus> GetRefreshStatuses(CancellationToken cancellation = default)
    {
        var token = _ssasConnection.GetAzureSsasTokenCredential().GetPowerBiToken(cancellation);
        var client = new PowerBIClient(token.Token, new Uri(PowerBiApiBaseUrl));

        var response = client.Admin.GetRefreshables(
            top: 100,
            filter: "lastRefresh ne null",
            cancellationToken: cancellation
        );

        return response.Value.Value
            .Select(refreshable => new FabricRefreshStatus(refreshable.Name, refreshable.LastRefresh?.Status))
            .ToList();
    }

    private static bool IsRefreshInProgress(FabricRefreshStatus status) =>
        status.Status?.Equals("Unknown", StringComparison.OrdinalIgnoreCase) == true ||
        status.Status?.Contains("progress", StringComparison.OrdinalIgnoreCase) == true;

    protected override ValueTask<string> DispatchXmlaRequestAsync(TOM.Server server, XmlaSoapRequest request, CancellationToken cancellationToken)
        => ValueTask.FromResult(SendXmlaRequestViaSdk(server, request, cancellationToken));
}
