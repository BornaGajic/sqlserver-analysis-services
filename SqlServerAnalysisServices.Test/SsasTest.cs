using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Service;
using SqlServerAnalysisServices.Settings;
using SqlServerAnalysisServices.Startup;

namespace SqlServerAnalysisServices.Test;

public class SsasTest : TestSetup
{
    public SsasTest()
    {
        var config = SetupConfiguration<SsasTest>();
        Container = SetupContainer(svc =>
        {
            svc.RegisterAnalysisServices(config); // The AnalysisService section: Provider, ConnectionString and Azure

            // or, a second server the section does not describe

            svc.RegisterAnalysisServices("localhost", new AnalysisServerSettings
            {
                Provider = AnalysisServerType.SqlServerAnalysisServices,
                ConnectionString = "Provider=MSOLAP.8;Data Source=localhost" // add your localhost database here
            });
        });
    }

    public IServiceProvider Container { get; private set; }

    [RunnableInDebugOnly]
    public void T01()
    {
        var ssas = Container.GetRequiredKeyedService<IAnalysisService>("localhost");

        var query = ssas.Query<Region>(Region.QueryRegion);

        var q =
            from item in query
            where item.RegionName == "California"
            select item;

        var qq = q.ToList();

        var cubes = ssas.GetDatabases().ToList();

        Console.Write(qq);
    }

    public class Region
    {
        public const string QueryRegion = """
        EVALUATE
            SELECTCOLUMNS(
                'Region',
                "RegionId", Region[Region Id],
                "RegionName", Region[Region Name]
            )
        """;

        public string RegionId { get; set; } = default!;
        public string RegionName { get; set; } = default!;
    }
}