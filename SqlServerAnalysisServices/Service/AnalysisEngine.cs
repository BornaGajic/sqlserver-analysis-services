using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;

using Dapper;
using Microsoft.AnalysisServices.AdomdClient;
using Microsoft.Extensions.Logging;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace SqlServerAnalysisServices.Service;

/// <summary>
/// Everything an <see cref="IAnalysisService"/> does that is the same whichever server it talks to:
/// opening connections, reading catalogs, running DAX and TMSL, and driving the server's lifecycle
/// through its <see cref="IAnalysisServerManager"/>. The implementations compose this and add only
/// what their provider does differently.
/// </summary>
internal class AnalysisEngine
{
    private static readonly TimeSpan QueryRetryDelay = TimeSpan.FromSeconds(1);

    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly Func<string, CancellationToken, bool> _isProcessing;
    private readonly ILogger _logger;

    /// <param name="isProcessing">
    /// How the owning service sees what is running - DMV locks on Analysis Services, refresh history
    /// on Fabric. The lifecycle operations below refuse to stop a server mid-refresh, and that is the
    /// one question they cannot answer themselves.
    /// </param>
    internal AnalysisEngine(
        SsasConnection ssasConnection,
        IAnalysisServerManager server,
        Func<string, CancellationToken, bool> isProcessing,
        ILogger logger
    ) : this(ssasConnection, server, isProcessing, logger, Task.Delay)
    {
    }

    internal AnalysisEngine(
        SsasConnection ssasConnection,
        IAnalysisServerManager server,
        Func<string, CancellationToken, bool> isProcessing,
        ILogger logger,
        Func<TimeSpan, CancellationToken, Task> delayAsync
    )
    {
        Connection = ssasConnection;
        Server = server;
        _isProcessing = isProcessing;
        _logger = logger;
        _delayAsync = delayAsync;
    }

    internal SsasConnection Connection { get; }
    internal IAnalysisServerManager Server { get; }

    internal ISsasDatabaseStructure DatabaseStructure(string databaseName = null)
    {
        var dbName = databaseName;

        if (string.IsNullOrEmpty(dbName))
        {
            using var connection = GetConnection();
            dbName = connection.Database;
        }

        return new SsasDatabaseStructure(dbName, this);
    }

    internal virtual AdomdConnection GetConnection(DaxQuerySettings querySettings = null)
    {
        Server.EnsureAvailable();

        var connection = new AdomdConnection(QueryConnectionString(Connection.ConnectionString, querySettings));

        if (Connection.Provider is not AnalysisServerType.SqlServerAnalysisServices)
        {
            connection.AccessToken = Connection.GetAzureSsasAccessToken();
            connection.OnAccessTokenExpired = oldToken => Connection.GetAzureSsasAccessToken();
        }

        return connection;
    }

    /// <summary>
    /// The server as it reports itself over the connection, for a deployment with no managed resource
    /// to ask.
    /// </summary>
    internal SsasServer GetConnectedServerDetails()
    {
        Server.EnsureAvailable();

        return Connection.GetConnectedServerDetails();
    }

    internal IEnumerable<SsasDatabase> GetDatabases(CancellationToken cancellation = default)
    {
        using var server = GetServer();

        foreach (TOM.Database database in server.Databases)
        {
            cancellation.ThrowIfCancellationRequested();

            yield return DatabaseStructure(database.Name).Properties();
        }
    }

    /// <summary>
    /// When each database last had its model structure changed, by database name, read
    /// over one connection: the catalogs, then each model's own structure time.
    /// </summary>
    internal IReadOnlyDictionary<string, DateTime> GetSchemaUpdateTimes(CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        using var server = GetConnection();
        server.Open();

        var catalogs = server.Query<SsasCatalog>(new CommandDefinition(SsasCatalog.CatalogQuery, cancellationToken: cancellationToken));

        foreach (var catalog in catalogs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            server.ChangeDatabase(catalog.Name);

            var model = server.Query<SsasModel>(new CommandDefinition(SsasModel.ModelQuery, cancellationToken: cancellationToken))
                .FirstOrDefault();

            // The model's own structure time where it has one, falling back to the catalog's last-modified,
            // which also moves for a data refresh.
            result[catalog.Name] = (model?.StructureModifiedTime ?? catalog.Modified).ToUniversalTime();
        }

        return result;
    }

    /// <summary>
    /// <paramref name="propertiesOnly"/> if set to true the server will only load server properties.
    /// </summary>
    internal virtual TOM.Server GetServer(bool propertiesOnly = false)
    {
        Server.EnsureAvailable();

        return Connection.CreateServer(propertiesOnly);
    }

    internal async ValueTask<SsasServer> GetServerDetailsAsync(CancellationToken cancellationToken = default)
        => Server.IsManageable
            ? await Server.GetServerAsync(cancellationToken)
            : GetConnectedServerDetails();

    internal bool IsProcessing(string databaseName = null, CancellationToken cancellation = default)
        => _isProcessing(databaseName, cancellation);

    internal ISsasRoleManager ManageDatabaseRoles(string databaseName) => new SsasRoleManager(databaseName, this);

    internal bool PauseServer(CancellationToken cancellationToken = default)
        => PauseServerAsync(cancellationToken).GetAwaiter().GetResult();

    internal async Task<bool> PauseServerAsync(CancellationToken cancellationToken = default)
    {
        if (!Server.IsManageable)
        {
            return false;
        }

        EnsureNotProcessing(await Server.IsActiveAsync(cancellationToken), cancellationToken);

        return await Server.PauseAsync(cancellationToken: cancellationToken);
    }

    internal int Process(Action<SsasProcessScriptBuilder> configurator, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(configurator);

        var scriptBuilder = new SsasProcessScriptBuilder();
        configurator(scriptBuilder);

        return Process(scriptBuilder.Build(), cancellation);
    }

    internal int Process(string script, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(script);

        using var connection = GetConnection();
        using var cmd = connection.CreateCommand();
        connection.Open();
        cmd.CommandText = script;
        using var cancellationRegistration = cancellation.Register(cmd.Cancel);

        return cmd.ExecuteNonQuery();
    }

    internal IEnumerable<T> Query<T>(DaxQuery query, CancellationToken cancellationToken = default)
        => RunQueryWithRetry(query, connection => connection.ExecuteQuery<T>(query, cancellationToken).ToList(), cancellationToken);

    internal IEnumerable<T> Query<T>(string query, object param = null, CancellationToken cancellationToken = default)
        => Query<T>(
            new DaxQuery
            {
                Query = query,
                Param = param
            },
            cancellationToken
        );

    /// <summary>
    /// The connection string a query opens with. For an identity in roles, the configured one plus its roles, its custom data
    /// and the query's database: roles hold for the session from the moment it opens, so unlike an effective user they cannot
    /// be switched onto an open connection, and the session never moves to another catalog after opening with them.
    /// </summary>
    internal static string QueryConnectionString(string connectionString, DaxQuerySettings querySettings)
    {
        if (querySettings?.Identity is not { Roles.Count: > 0 } identity)
            return connectionString;

        var builder = new OlapConnectionStringBuilder(connectionString)
        {
            ["Roles"] = string.Join(",", identity.Roles)
        };

        if (!string.IsNullOrWhiteSpace(identity.CustomData))
            builder["CustomData"] = identity.CustomData;

        if (!string.IsNullOrWhiteSpace(querySettings.Database))
            builder.InitialCatalog = querySettings.Database;

        return builder.BuildConnectionString();
    }

    /// <summary>
    /// Runs <paramref name="execute"/> on a new connection for <paramref name="query"/>, and once more on another new connection
    /// after a short delay when the first attempt fails in a way <see cref="AnalysisTransientFaultHandling.IsTransient"/> says
    /// another attempt can fix. A Fabric model that has moved to another node fails the connection that reached the old one,
    /// and for a while after the move only some new connections are routed to where the model now is.
    /// </summary>
    internal TResult RunQueryWithRetry<TResult>(DaxQuery query, Func<AdomdConnection, TResult> execute, CancellationToken cancellationToken)
    {
        try
        {
            return RunQueryOnNewConnection(query, execute);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && AnalysisTransientFaultHandling.IsTransient(ex))
        {
            _logger.LogWarning(
                ex,
                "Query failed with error codes {ErrorCodes} and connection cause {ConnectionCause}; retrying on a new connection in {RetryDelay}",
                AnalysisTransientFaultHandling.ErrorCodes(ex),
                AnalysisTransientFaultHandling.ConnectionCause(ex),
                QueryRetryDelay
            );
            _delayAsync(QueryRetryDelay, cancellationToken).GetAwaiter().GetResult();

            return RunQueryOnNewConnection(query, execute);
        }
    }

    internal T Scalar<T>(DaxQuery query, CancellationToken cancellationToken = default)
        => RunQueryWithRetry(query, connection => connection.ExecuteScalar<T>(query, cancellationToken), cancellationToken);

    /// <summary>
    /// A blank tier is how a caller says it does not scale, so it is an answer rather than an
    /// error - without this it reaches the manager's own tier guard and throws.
    /// </summary>
    internal async Task<bool> ScaleAsync(string skuTier, bool withShutdown, CancellationToken cancellationToken = default)
    {
        if (!Server.IsManageable || !Server.IsSkuSupported(skuTier))
        {
            return false;
        }

        EnsureNotProcessing(await Server.IsActiveAsync(cancellationToken), cancellationToken);

        return await Server.ScaleAsync(skuTier, withShutdown, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Applies the request's identity, then hands it to <paramref name="dispatch"/> - the
    /// one part of an XMLA round trip that depends on the endpoint.
    /// </summary>
    internal async ValueTask<string> SendXmlaRequestAsync(
        XmlaSoapRequest request,
        Func<TOM.Server, XmlaSoapRequest, CancellationToken, ValueTask<string>> dispatch,
        CancellationToken cancellationToken = default
    )
    {
        using var server = GetServer();

        if (request.Settings?.Identity is AnalysisServiceIdentity identity)
        {
            request = request with
            {
                Request = XmlaParsing.ApplyIdentity(request.Request, identity)
            };
        }

        return await dispatch(server, request, cancellationToken);
    }

    internal bool StartServer(CancellationToken cancellationToken = default)
        => Server.IsManageable && Server.Start(cancellationToken: cancellationToken);

    internal Task<bool> StartServerAsync(CancellationToken cancellationToken = default)
        => Server.IsManageable
            ? Server.StartAsync(cancellationToken: cancellationToken)
            : Task.FromResult(false);

    /// <summary>
    /// Opens a connection and lists the server's catalogs: the cheapest question that proves the server
    /// answers. Throws when it does not.
    /// </summary>
    internal void TestConnection(CancellationToken cancellationToken = default)
    {
        using var server = GetConnection();
        server.Open();

        _ = server.Query<SsasCatalog>(new CommandDefinition(SsasCatalog.CatalogQuery, cancellationToken: cancellationToken));
    }

    // A server that is already stopped is not refreshing anything, and asking would open a connection
    // to it - which on Fabric would resume the capacity this call is about to pause.
    private void EnsureNotProcessing(bool isRunning, CancellationToken cancellationToken)
    {
        if (isRunning && IsProcessing(cancellation: cancellationToken))
        {
            throw new Exception("A database is currently being processed.");
        }
    }

    private TResult RunQueryOnNewConnection<TResult>(DaxQuery query, Func<AdomdConnection, TResult> execute)
    {
        using var connection = GetConnection(query.Settings);

        return execute(connection);
    }
}
