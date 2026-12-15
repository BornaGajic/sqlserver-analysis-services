using Microsoft.Extensions.Options;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Service;
using SqlServerAnalysisServices.Settings;
using Xunit;

namespace SqlServerAnalysisServices.Test;

/// <summary>
/// The provider is configuration, not something to be re-derived per call, so the factory settles the
/// implementation and the manager once - and refuses a provider the connection string contradicts.
/// </summary>
public class AnalysisServiceFactoryTests
{
    private const string FabricConnectionString = "Provider=MSOLAP.8;Data Source=powerbi://api.powerbi.com/v1.0/myorg/workspace";
    private const string AzureConnectionString = "Provider=MSOLAP.8;Data Source=asazure://westus.asazure.windows.net/server-name";
    private const string LocalConnectionString = "Provider=MSOLAP.8;Data Source=localhost";

    /// <summary>
    /// Coordinates and an identity both: a Fabric capacity is only manageable with one, where an Azure
    /// Analysis Services server needs just the subscription and resource group.
    /// </summary>
    private static readonly AzureResource Identity = new()
    {
        TenantId = "tenant-id",
        ClientId = "client-id",
        ClientSecret = "client-secret",
        SubscriptionId = "subscription-id",
        ResourceGroupName = "resource-group",
        ResourceName = "resource-name"
    };

    /// <summary>The same resource without the identity, which a Fabric capacity also needs.</summary>
    private static readonly AzureResource Coordinates = new()
    {
        TenantId = "tenant-id",
        SubscriptionId = "subscription-id",
        ResourceGroupName = "resource-group",
        ResourceName = "resource-name"
    };

    /// <summary>
    /// Each provider answers to more than one scheme: Power BI Desktop writes <c>pbiazure://</c> where
    /// the XMLA endpoint is <c>powerbi://</c>, and Azure Analysis Services takes <c>link://</c> for a
    /// server alias. The cross-check has to accept all of them or it rejects a valid deployment.
    /// </summary>
    [Theory]
    [InlineData(AnalysisServerType.Fabric, "Provider=MSOLAP;Data Source=pbiazure://api.powerbi.com")]
    [InlineData(AnalysisServerType.AzureAnalysisServices, "Provider=MSOLAP.8;Data Source=link://westus.asazure.windows.net/server-name")]
    public void Create_AcceptsEverySchemeAProviderAnswersTo(AnalysisServerType provider, string connectionString)
    {
        Build(provider, connectionString).Server.IsManageable.Should().BeTrue();
    }

    [Theory]
    [InlineData(AnalysisServerType.Fabric, FabricConnectionString, typeof(FabricAnalysisService))]
    [InlineData(AnalysisServerType.AzureAnalysisServices, AzureConnectionString, typeof(ClassicAnalysisService))]
    [InlineData(AnalysisServerType.SqlServerAnalysisServices, LocalConnectionString, typeof(ClassicAnalysisService))]
    public void Create_BuildsTheImplementationTheProviderNames(
        AnalysisServerType provider,
        string connectionString,
        Type expected)
    {
        Build(provider, connectionString).Should().BeOfType(expected);
    }

    [Theory]
    [InlineData(AnalysisServerType.Fabric, FabricConnectionString, typeof(FabricCapacityManager))]
    [InlineData(AnalysisServerType.AzureAnalysisServices, AzureConnectionString, typeof(AnalysisServerManager))]
    [InlineData(AnalysisServerType.SqlServerAnalysisServices, LocalConnectionString, typeof(UnmanagedAnalysisServerManager))]
    public void Create_GivesEachProviderTheManagerForItsResource(
        AnalysisServerType provider,
        string connectionString,
        Type expected)
    {
        Build(provider, connectionString).Server.Should().BeOfType(expected);
    }

    /// <summary>
    /// The one failure a discriminator introduces. Left unchecked it surfaces much later, as a call
    /// against a resource type that does not exist.
    /// </summary>
    [Theory]
    [InlineData(AnalysisServerType.Fabric, AzureConnectionString)]
    [InlineData(AnalysisServerType.AzureAnalysisServices, FabricConnectionString)]
    [InlineData(AnalysisServerType.SqlServerAnalysisServices, FabricConnectionString)]
    public void Create_WhenTheConnectionContradictsTheProvider_SaysSo(AnalysisServerType provider, string connectionString)
    {
        var act = () => Build(provider, connectionString);

        act.Should().Throw<InvalidOperationException>().WithMessage("*AnalysisService*provider*");
    }

    /// <summary>
    /// An instance we do not host has no resource to start, pause or scale, and says so rather than
    /// pretending to have one.
    /// </summary>
    [Fact]
    public void Create_ForSqlServerAnalysisServices_HasNothingToManage()
    {
        var server = Build(AnalysisServerType.SqlServerAnalysisServices, LocalConnectionString).Server;

        server.IsManageable.Should().BeFalse();
        server.Invoking(x => x.Start()).Should().Throw<NotSupportedException>();
    }

    /// <summary>
    /// A caller that scales on a schedule may have no tier configured, so a blank tier has to be an
    /// answer it can act on rather than an exception on every run.
    /// </summary>
    [Theory]
    [InlineData(AnalysisServerType.Fabric, FabricConnectionString)]
    [InlineData(AnalysisServerType.AzureAnalysisServices, AzureConnectionString)]
    public async Task Scaling_WithoutATierConfigured_IsNotAllowedAndDoesNotThrow(
        AnalysisServerType provider,
        string connectionString)
    {
        var ssas = Build(provider, connectionString);

        ssas.Server.IsManageable.Should().BeTrue();
        (await ssas.ScaleAsync("", withShutdown: false)).Should().BeFalse();
    }

    /// <summary>
    /// Nothing here is misconfigured - an instance we do not host simply has no resource to act on, so
    /// the lifecycle calls answer rather than throw.
    /// </summary>
    [Fact]
    public async Task SqlServerAnalysisServices_IsNotManageable()
    {
        var ssas = Build(AnalysisServerType.SqlServerAnalysisServices, LocalConnectionString);

        ssas.Server.IsManageable.Should().BeFalse();
        (await ssas.StartServerAsync()).Should().BeFalse();
        (await ssas.ScaleAsync("F8")).Should().BeFalse();
    }

    /// <summary>
    /// Reads answer, commands refuse: asking an unmanaged server about itself is reasonable and gets
    /// "nothing to report", while telling it to start is a mistake worth hearing about.
    /// </summary>
    [Fact]
    public async Task UnmanagedServer_AnswersReadsAndRefusesCommands()
    {
        var server = Build(AnalysisServerType.SqlServerAnalysisServices, LocalConnectionString).Server;

        server.IsManageable.Should().BeFalse();

        // Whether an instance is listening on localhost depends on the machine, so what is asserted is
        // that the reads answer - consistently, and without throwing - rather than which answer.
        var details = await server.GetServerAsync();

        details.State.Should().BeOneOf(AnalysisServerState.Active, AnalysisServerState.Unknown);
        server.IsActive().Should().Be(details.IsOnline);
        (await server.IsActiveAsync()).Should().Be(details.IsOnline);

        server.Invoking(x => x.Start()).Should().Throw<NotSupportedException>();
        await server.Invoking(x => x.PauseAsync()).Should().ThrowAsync<NotSupportedException>();
        await server.Invoking(x => x.ScaleAsync("F8", withShutdown: false)).Should().ThrowAsync<NotSupportedException>();
    }

    /// <summary>
    /// A Fabric capacity needs an identity as well as coordinates, so naming the resource is not enough
    /// on its own - unlike an Azure Analysis Services server, which is manageable under ambient identity.
    /// </summary>
    [Fact]
    public void Fabric_WithoutAnIdentity_IsNotManageable()
    {
        Build(Settings(AnalysisServerType.Fabric, FabricConnectionString, Coordinates))
            .Server.IsManageable.Should().BeFalse();
    }

    /// <summary>
    /// Fabric capacities are the F series, so a tier belonging to another provider is caught here rather
    /// than at Azure with a less obvious message.
    /// </summary>
    [Theory]
    [InlineData("F8", true)]
    [InlineData("S1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Fabric_SupportsOnlyFabricSkus(string skuTier, bool expected)
    {
        Build(AnalysisServerType.Fabric, FabricConnectionString).Server.IsSkuSupported(skuTier).Should().Be(expected);
    }

    [Theory]
    [InlineData("S1", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void AzureAnalysisServices_SupportsAnyNamedSku(string skuTier, bool expected)
    {
        Build(AnalysisServerType.AzureAnalysisServices, AzureConnectionString).Server.IsSkuSupported(skuTier).Should().Be(expected);
    }

    /// <summary>
    /// Settings passed in decide the server, not the configured ones, so a second one can be described by
    /// something other than the AnalysisService section.
    /// </summary>
    [Fact]
    public void Create_WithSettings_IgnoresTheConfiguredOnes()
    {
        var configured = Settings(AnalysisServerType.SqlServerAnalysisServices, LocalConnectionString);
        var factory = new AnalysisServiceFactory(BuildServiceProvider(configured));

        factory.Create().Should().BeOfType<ClassicAnalysisService>();
        factory.Create(Settings(AnalysisServerType.Fabric, FabricConnectionString))
            .Should()
            .BeOfType<FabricAnalysisService>();
    }

    [Fact]
    public void Create_WithoutSettings_SaysSo()
    {
        var factory = new AnalysisServiceFactory(
            BuildServiceProvider(Settings(AnalysisServerType.SqlServerAnalysisServices, LocalConnectionString)));

        factory.Invoking(x => x.Create(null)).Should().Throw<ArgumentNullException>();
    }

    /// <summary>
    /// The factory is registered as a singleton and hands out connections to more than one server, so
    /// building one cannot be allowed to disturb those already built.
    /// </summary>
    [Fact]
    public void Create_ForTwoServers_KeepsThemApart()
    {
        var factory = new AnalysisServiceFactory(
            BuildServiceProvider(Settings(AnalysisServerType.Fabric, FabricConnectionString)));

        var manageable = factory.Create(Settings(AnalysisServerType.Fabric, FabricConnectionString));
        var unmanageable = factory.Create(Settings(AnalysisServerType.Fabric, FabricConnectionString, Coordinates));

        manageable.Server.IsManageable.Should().BeTrue();
        unmanageable.Server.IsManageable.Should().BeFalse();
    }

    private static IAnalysisService Build(AnalysisServerType provider, string connectionString)
        => Build(Settings(provider, connectionString));

    private static IAnalysisService Build(AnalysisServerSettings settings)
        => new AnalysisServiceFactory(BuildServiceProvider(settings)).Create(settings);

    private static AnalysisServerSettings Settings(
        AnalysisServerType provider,
        string connectionString,
        AzureResource? azure = null)
        => new()
        {
            Provider = provider,
            ConnectionString = connectionString,
            Azure = azure ?? Identity
        };

    private static ServiceProvider BuildServiceProvider(AnalysisServerSettings settings)
    {
        var services = new ServiceCollection();

        services.AddSingleton(Options.Create(settings));

        return services.BuildServiceProvider();
    }
}
