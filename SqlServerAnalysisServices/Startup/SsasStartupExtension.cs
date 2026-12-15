using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Service;
using SqlServerAnalysisServices.Settings;
using SqlServerAnalysisServices.Utility;

namespace SqlServerAnalysisServices.Startup;

public static class SsasStartupExtension
{
    /// <summary>
    /// Adds a keyed <see cref="IAnalysisService"/> singleton connected as <paramref name="settings"/>
    /// describes, for a caller whose server is not the configured one; retrieve it using
    /// <see cref="FromKeyedServicesAttribute"/>. It is built through <see cref="IAnalysisServiceFactory"/>, so call
    /// <see cref="RegisterAnalysisServices(IServiceCollection, IConfiguration)"/> first.
    /// </summary>
    public static IServiceCollection RegisterAnalysisServices(
        this IServiceCollection services,
        string key,
        AnalysisServerSettings settings
    )
    {
        ArgumentNullException.ThrowIfNull(settings);

        services.TryAddKeyedSingleton<IAnalysisService>(
            key,
            (serviceProvider, _) => serviceProvider.GetRequiredService<IAnalysisServiceFactory>().Create(settings)
        );

        return services;
    }

    /// <summary>
    /// Registers the <see cref="IAnalysisService"/> singleton connected as <see cref="AnalysisServerSettings"/>
    /// describes, built on first use, with <see cref="IAnalysisServiceFactory"/> and the analysis options.
    /// </summary>
    public static IServiceCollection RegisterAnalysisServices(this IServiceCollection services, IConfiguration configuration)
    {
        SqlMapperUtility.TryAddSqlTypeHandlers();

        services.AddLogging();
        services.TryAddOptions<AnalysisServerSettings>(configuration);

        services.TryAddSingleton<IAnalysisServiceFactory, AnalysisServiceFactory>();
        services.TryAddSingleton(serviceProvider => serviceProvider.GetRequiredService<IAnalysisServiceFactory>().Create());

        return services;
    }
}
