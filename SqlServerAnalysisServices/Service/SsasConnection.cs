using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;
using Azure.Core;
using SqlServerAnalysisServices.Extensions;
using System.Text.RegularExpressions;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace SqlServerAnalysisServices.Service;

public partial class SsasConnection
{
    private readonly AzureTokenCredentialService _azTokenService;

    public SsasConnection(AzureTokenCredentialService azTokenService, AnalysisServerType provider)
    {
        _azTokenService = azTokenService;
        Provider = provider;
    }

    internal AzureResource AzureResource { get; private set; }

    internal string ConnectionString => ConnectionStringBuilder.ConnectionString;

    internal string DataSource => ConnectionStringBuilder.DataSource;

    /// <summary>
    /// Which product is at the other end. Configuration states it, so nothing here reads it back out
    /// of the data source.
    /// </summary>
    internal AnalysisServerType Provider { get; }

    private OlapConnectionStringBuilder ConnectionStringBuilder { get; set; } = new();

    /// <summary>
    /// Points the connection at <paramref name="connectionString"/>. For a server hosted on Azure
    /// <paramref name="azureResource"/> carries the identity that reaches it; for an instance we do
    /// not host it may be null or empty.
    /// </summary>
    public virtual SsasConnection UsingConnectionString(string connectionString, AzureResource azureResource)
    {
        azureResource ??= new();

        ConnectionStringBuilder = new OlapConnectionStringBuilder(connectionString);

        if (Provider is not AnalysisServerType.SqlServerAnalysisServices)
        {
            if (azureResource == new AzureResource())
            {
                throw new Exception($"Parameter '{nameof(azureResource)}' is empty. When configuring SSAS located on Azure you must provide '{azureResource}' information.");
            }

            if (ConnectionStringBuilder.UserId is { } userName)
            {
                azureResource = azureResource with { Username = userName };
            }

            if (ConnectionStringBuilder.Password is { } password)
            {
                azureResource = azureResource with { Password = password };
                ConnectionStringBuilder.Password = null;
            }

            AzureResource = azureResource;
        }
        else
        {
            ApplyConnectionCredentials(azureResource);
            AzureResource = null;
        }

        return this;
    }

    /// <summary>
    /// A tabular server connected over this connection. <paramref name="propertiesOnly"/> loads the server's
    /// own properties without its databases.
    /// </summary>
    internal virtual TOM.Server CreateServer(bool propertiesOnly = false)
    {
        var server = CreateUnconnectedServer();

        try
        {
            server.Connect(ConnectionString, propertiesOnly);
        }
        catch
        {
            server.Dispose();
            throw;
        }

        return server;
    }

    private TOM.Server CreateUnconnectedServer()
    {
        var server = new TOM.Server();

        if (Provider is not AnalysisServerType.SqlServerAnalysisServices)
        {
            server.AccessToken = GetAzureSsasAccessToken();
            server.OnAccessTokenExpired = oldToken => GetAzureSsasAccessToken();
        }

        return server;
    }

    /// <summary>
    /// Creates an Access Token for Azure hosted Analysis Services. Reuses <see cref="TokenCredential"/> instances from the memory cache in order to utilize MSALs internal cache (see: <see cref="TokenCredential.GetToken(TokenRequestContext, CancellationToken)"/>)
    /// </summary>
    internal virtual Microsoft.AnalysisServices.AccessToken GetAzureSsasAccessToken(CancellationToken cancellation = default)
    {
        AccessToken token;

        if (Provider is AnalysisServerType.Fabric)
        {
            token = GetAzureSsasTokenCredential().GetPowerBiToken(cancellation);
        }
        else
        {
            var regexMatch = RegionFromDataSourceRegex().Match(DataSource);

            if (!regexMatch.Success)
            {
                throw new Exception("""
                Invalid connection string.
                -------------------------
                Valid values for Azure Analysis Services include <protocol>://<region>/<servername> where protocol is string asazure or
                link when using a server name alias, region is the Uri where the server was created (for example, westus.asazure.windows.net),
                and servername is the name of your unique server within the region.
                """);
            }

            var region = regexMatch.Groups["Region"].Value;
            token = GetAzureSsasTokenCredential().GetAnalysisServicesToken(region, cancellation);
        }

        return new Microsoft.AnalysisServices.AccessToken(token.Token, token.ExpiresOn, this);
    }

    /// <summary>
    /// Returns <see cref="TokenCredential"/> used to retreive a new SSAS Azure access token. Configured for this specific <see cref="AnalysisService"/> instance.
    /// </summary>
    internal virtual TokenCredential GetAzureSsasTokenCredential() => _azTokenService.GetAzureTokenCredential(AzureResource);

    /// <summary>
    /// The server as it reports itself over the connection - what can be known without a managed
    /// resource to ask. It answers or it does not, so running and unreachable is the whole of what
    /// this can tell apart.
    /// </summary>
    internal SsasServer GetConnectedServerDetails()
    {
        using var server = CreateUnconnectedServer();

        try
        {
            server.Connect(ConnectionString, propertiesOnly: true);
        }
        catch (Exception)
        {
            return new SsasServer { State = AnalysisServerState.Unknown };
        }

        return new SsasServer
        {
            Name = server.Name,
            FullName = server.Name,
            Created = server.CreatedTimestamp,
            State = server.Connected ? AnalysisServerState.Active : AnalysisServerState.Unknown,
            CreatedBy = server.Name,
            Location = server.ServerLocation.ToString(),
            LastModified = server.LastSchemaUpdate
        };
    }

    [GeneratedRegex(@"asazure:\/\/(?'Region'.*?)\.", RegexOptions.Compiled)]
    protected static partial Regex RegionFromDataSourceRegex();

    /// <summary>
    /// Puts a user name and password from the resolved credential onto the connection, which is how
    /// an instance we do not host authenticates - it takes no token.
    /// </summary>
    /// <remarks>
    /// Only a <c>UsernamePassword</c> credential carries these, so nothing else reaches here. They
    /// replace whichever form the connection string already used, so a password in configuration and
    /// one in the credential cannot both end up on the connection.
    /// </remarks>
    private void ApplyConnectionCredentials(AzureResource azureResource)
    {
        if (!string.IsNullOrWhiteSpace(azureResource.Username))
        {
            ConnectionStringBuilder.UserId = azureResource.Username;
        }

        if (!string.IsNullOrWhiteSpace(azureResource.Password))
        {
            ConnectionStringBuilder.Password = azureResource.Password;
        }
    }
}