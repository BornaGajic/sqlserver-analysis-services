using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;

namespace SqlServerAnalysisServices.Service;

/// <summary>
/// Builds the implementation the <see cref="AnalysisServerType"/> in the settings calls for, along
/// with the manager for whatever resource sits behind it.
/// </summary>
public class AnalysisServiceFactory : IAnalysisServiceFactory
{
    private readonly IServiceProvider _serviceProvider;

    public AnalysisServiceFactory(IServiceProvider serviceProvider) => _serviceProvider = serviceProvider;

    /// <inheritdoc/>
    public IAnalysisService Create()
        => Create(_serviceProvider.GetRequiredService<IOptions<AnalysisServerSettings>>().Value);

    /// <inheritdoc/>
    public IAnalysisService Create(AnalysisServerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var connection = InitializeConnection(settings);

        EnsureProviderMatchesConnection(settings.Provider, connection);

        return settings.Provider switch
        {
            AnalysisServerType.Fabric => ActivatorUtilities.CreateInstance<FabricAnalysisService>(
                _serviceProvider,
                connection,
                new FabricCapacityManager(connection)
            ),

            AnalysisServerType.AzureAnalysisServices => ActivatorUtilities.CreateInstance<ClassicAnalysisService>(
                _serviceProvider,
                connection,
                new AnalysisServerManager(connection)
            ),

            _ => ActivatorUtilities.CreateInstance<ClassicAnalysisService>(
                _serviceProvider,
                connection,
                new UnmanagedAnalysisServerManager(connection)
            )
        };
    }

    /// <summary>
    /// The one failure a discriminator introduces: a provider that disagrees with the endpoint the
    /// connection string names. Caught here rather than on the first call against the wrong API.
    /// </summary>
    private static void EnsureProviderMatchesConnection(AnalysisServerType provider, SsasConnection connection)
    {
        // The only place a data source is still read for its scheme. Everywhere else takes the
        // provider as configured - this exists to catch the two disagreeing.
        //
        // More than one scheme reaches each: Power BI Desktop writes pbiazure:// where the XMLA
        // endpoint is powerbi://, and Azure Analysis Services answers to link:// for a server alias
        // as well as asazure://. Anything unrecognised is an instance we do not host.
        var named = connection.DataSource switch
        {
            { } source when StartsWithAny(source, "powerbi://", "pbiazure://")
                => AnalysisServerType.Fabric,
            { } source when StartsWithAny(source, "asazure://", "link://")
                => AnalysisServerType.AzureAnalysisServices,
            _ => AnalysisServerType.SqlServerAnalysisServices
        };

        if (named != provider)
        {
            throw new InvalidOperationException(
                $"'{AnalysisServerSettings.ConfigurationKey}' names provider {provider}, but its connection string points at {named}.");
        }
    }

    private static bool StartsWithAny(string source, params string[] schemes)
        => schemes.Any(scheme => source.StartsWith(scheme, StringComparison.OrdinalIgnoreCase));

    private static SsasConnection InitializeConnection(AnalysisServerSettings settings)
        => new SsasConnection(new AzureTokenCredentialService(), settings.Provider)
            .UsingConnectionString(settings.ConnectionString, settings.Azure ?? new AzureResource());
}
