using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;

using Dapper;
using Microsoft.Extensions.Logging;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace SqlServerAnalysisServices.Service;

/// <summary>
/// Analysis Services proper - a local SSAS instance or an Azure Analysis Services server. Both speak
/// the same XMLA and expose the same DMVs; only an Azure server has a resource to start, pause and
/// scale, which is what its <see cref="IAnalysisServerManager"/> reports on.
/// </summary>
// DMV query: https://www.sqlservercentral.com/articles/monitor-current-analysis-services-activity
public class ClassicAnalysisService : AnalysisService
{
    private readonly AnalysisServerType _provider;

    public ClassicAnalysisService(
        SsasConnection ssasConnection,
        IAnalysisServerManager server,
        ILogger<ClassicAnalysisService> logger = null
    ) : base(ssasConnection, server, logger)
    {
        _provider = ssasConnection.Provider;
    }

    internal ClassicAnalysisService(AnalysisServerType provider, IAnalysisServerManager server, AnalysisEngine engine)
        : base(server, engine)
    {
        _provider = provider;
    }

    public override void CancelProcessing(string databaseName, CancellationToken cancellation = default)
    {
        var dbLockSpids =
            from @lock in GetSsasLocks(databaseName, cancellation)
            where @lock.LOCK_TYPE is SsasLockType.LOCK_WRITE or SsasLockType.LOCK_READ
            select @lock.SPID;

        cancellation.ThrowIfCancellationRequested();

        using var server = _engine.GetServer();

        foreach (var sessionId in dbLockSpids)
        {
            server.CancelSession(sessionId, true);
        }
    }

    public override IEnumerable<SsasLock> GetSsasLocks(string databaseName = null, CancellationToken cancellation = default)
    {
        using var connection = _engine.GetConnection();
        connection.Open();

        return from ssasLock in connection.Query<SsasLock>(new CommandDefinition("SELECT * FROM [$SYSTEM].[DISCOVER_LOCKS]", cancellationToken: cancellation))
               join ssasSession in connection.Query<SsasSession>(new CommandDefinition("SELECT * FROM [$SYSTEM].[DISCOVER_SESSIONS]", cancellationToken: cancellation))
                   on ssasLock.SPID equals ssasSession.SESSION_SPID
               where
                   string.IsNullOrWhiteSpace(databaseName) || ssasSession.SESSION_CURRENT_DATABASE == databaseName
               select ssasLock with
               {
                   Session = ssasSession
               };
    }

    protected internal virtual Task<string> SendCloudXmlaRequestAsync(TOM.Server server, XmlaSoapRequest request, CancellationToken cancellationToken = default)
        => server.SendCloudXmlaRequestAsync(request, cancellationToken);

    // An Azure Analysis Services server takes the request over HTTPS with a bearer token; an instance
    // we do not host is reached through the SDK's own transport.
    protected override async ValueTask<string> DispatchXmlaRequestAsync(TOM.Server server, XmlaSoapRequest request, CancellationToken cancellationToken)
        => _provider is AnalysisServerType.AzureAnalysisServices
            ? await SendCloudXmlaRequestAsync(server, request, cancellationToken)
            : SendXmlaRequestViaSdk(server, request, cancellationToken);
}