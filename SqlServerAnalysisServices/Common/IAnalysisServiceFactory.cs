using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;

namespace SqlServerAnalysisServices.Common;

public interface IAnalysisServiceFactory
{
    /// <summary>
    /// Builds against the configured <see cref="AnalysisServerSettings"/>.
    /// </summary>
    IAnalysisService Create();

    /// <summary>
    /// Builds against <paramref name="settings"/> rather than the configured ones, for a caller whose
    /// server is not the one the rest of the application talks to.
    /// </summary>
    IAnalysisService Create(AnalysisServerSettings settings);
}
