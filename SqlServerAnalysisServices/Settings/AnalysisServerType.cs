using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;

namespace SqlServerAnalysisServices.Settings;

/// <summary>
/// Which kind of server the connection points at. It decides the implementation, the resource that can
/// be started and paused, and how an XMLA request travels.
/// </summary>
public enum AnalysisServerType
{
    /// <summary>An MS Sql Analysis Services instance.</summary>
    SqlServerAnalysisServices,

    /// <summary>Azure Analysis Services - an ARM server that can be resumed, suspended and scaled.</summary>
    AzureAnalysisServices,

    /// <summary>A Fabric / Power BI Premium XMLA endpoint, backed by a capacity.</summary>
    Fabric
}
