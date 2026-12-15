using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Model;

namespace SqlServerAnalysisServices.Settings;

public record AnalysisServerSettings : IConfigurationSetting
{
    public static string ConfigurationKey => "AnalysisService";

    /// <summary>
    /// Which product the connection points at. Defaults to the one with nothing to manage, so a
    /// configuration that says nothing gets no Azure behaviour by accident; a data source that disagrees
    /// with it fails when the service is built rather than on the first call.
    /// </summary>
    public AnalysisServerType Provider { get; init; } = AnalysisServerType.SqlServerAnalysisServices;
    public string ConnectionString { get; init; }
    public AzureResource Azure { get; init; }
}
