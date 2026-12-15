using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace SqlServerAnalysisServices.Service;

public abstract class AnalysisService : IAnalysisService
{
    private protected readonly AnalysisEngine _engine;

    protected AnalysisService(
        SsasConnection ssasConnection,
        IAnalysisServerManager server,
        ILogger logger
    )
    {
        Server = server;
        _engine = new AnalysisEngine(ssasConnection, server, IsProcessing, logger ?? NullLogger.Instance);
    }

    private protected AnalysisService(IAnalysisServerManager server, AnalysisEngine engine)
    {
        Server = server;
        _engine = engine;
    }

    /// <inheritdoc/>
    public IAnalysisServerManager Server { get; }

    public abstract void CancelProcessing(string databaseName, CancellationToken cancellation = default);

    /// <inheritdoc/>
    public ISsasDatabaseStructure DatabaseStructure(string databaseName = null)
        => _engine.DatabaseStructure(databaseName);

    public IEnumerable<SsasDatabase> GetDatabases(CancellationToken cancellationToken = default)
        => _engine.GetDatabases(cancellationToken);

    public IReadOnlyDictionary<string, DateTime> GetSchemaUpdateTimes(CancellationToken cancellationToken = default)
        => _engine.GetSchemaUpdateTimes(cancellationToken);

    public ValueTask<SsasServer> GetServerDetailsAsync(CancellationToken cancellationToken = default)
        => _engine.GetServerDetailsAsync(cancellationToken);

    public abstract IEnumerable<SsasLock> GetSsasLocks(string databaseName = null, CancellationToken cancellation = default);

    /// <inheritdoc/>
    public bool IsProcessing(string databaseName = null, CancellationToken cancellation = default)
        => GetSsasLocks(databaseName, cancellation).Any(@lock => @lock.LOCK_TYPE is SsasLockType.LOCK_WRITE or SsasLockType.LOCK_READ);

    public ISsasRoleManager ManageDatabaseRoles(string databaseName) => _engine.ManageDatabaseRoles(databaseName);

    public bool PauseServer(CancellationToken cancellationToken = default)
        => _engine.PauseServer(cancellationToken);

    public Task<bool> PauseServerAsync(CancellationToken cancellationToken = default)
        => _engine.PauseServerAsync(cancellationToken);

    public int Process(string script, CancellationToken cancellation = default)
        => _engine.Process(script, cancellation);

    public int Process(Action<SsasProcessScriptBuilder> configurator, CancellationToken cancellation = default)
        => _engine.Process(configurator, cancellation);

    public IEnumerable<T> Query<T>(string query, object param = null, CancellationToken cancellationToken = default)
        => _engine.Query<T>(query, param, cancellationToken);

    public IEnumerable<T> Query<T>(DaxQuery query, CancellationToken cancellationToken = default)
        => _engine.Query<T>(query, cancellationToken);

    public T Scalar<T>(DaxQuery query, CancellationToken cancellationToken = default)
        => _engine.Scalar<T>(query, cancellationToken);

    public Task<bool> ScaleAsync(string skuTier, CancellationToken cancellationToken = default)
        => ScaleAsync(skuTier, withShutdown: false, cancellationToken);

    public Task<bool> ScaleAsync(string skuTier, bool withShutdown, CancellationToken cancellationToken = default)
        => _engine.ScaleAsync(skuTier, withShutdown, cancellationToken);

    public ValueTask<string> SendXmlaRequestAsync(XmlaSoapRequest request, CancellationToken cancellationToken = default)
        => _engine.SendXmlaRequestAsync(request, DispatchXmlaRequestAsync, cancellationToken);

    public bool StartServer(CancellationToken cancellationToken = default)
        => _engine.StartServer(cancellationToken);

    public Task<bool> StartServerAsync(CancellationToken cancellationToken = default)
        => _engine.StartServerAsync(cancellationToken);

    public void TestConnection(CancellationToken cancellationToken = default)
        => _engine.TestConnection(cancellationToken);

    protected internal virtual string SendXmlaRequestViaSdk(TOM.Server server, XmlaSoapRequest request, CancellationToken cancellationToken = default)
        => server.SendXmlaRequestViaSdk(request, cancellationToken);

    /// <summary>
    /// Hands an XMLA request to the server over whichever transport this endpoint accepts.
    /// </summary>
    protected abstract ValueTask<string> DispatchXmlaRequestAsync(TOM.Server server, XmlaSoapRequest request, CancellationToken cancellationToken);
}