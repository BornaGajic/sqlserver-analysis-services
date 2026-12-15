using Azure;
using Azure.Core;
using Azure.ResourceManager.Analysis;
using Azure.ResourceManager.Analysis.Models;
using Moq;
using AwesomeAssertions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Service;
using SqlServerAnalysisServices.Settings;
using Xunit;

namespace SqlServerAnalysisServices.Test;

/// <summary>
/// The Azure Analysis Services half of the split. A local instance runs through the same
/// implementation, which is why "not configured" is a state it has to answer for rather than fail on.
/// </summary>
public class ClassicSsasTests
{
    private const string AzureConnectionString = "Provider=MSOLAP.8;Data Source=asazure://westus.asazure.windows.net/server-name";
    private const string LocalConnectionString = "Provider=MSOLAP.8;Data Source=localhost";

    private sealed class TestAnalysisServerManager : AnalysisServerManager
    {
        public TestAnalysisServerManager(string connectionString, AzureResource? azure = null)
            : base(CreateConnection(connectionString, azure))
        {
        }

        // Server operations in the order the manager issued them, so the sequence is observable
        // without a live server.
        public List<string> Operations { get; } = [];

        public AnalysisState State { get; init; } = AnalysisState.Succeeded;

        protected override AnalysisServerData GetServerData(CancellationToken cancellationToken)
            => ArmAnalysisModelFactory.AnalysisServerData(
                name: "server-name",
                location: new AzureLocation("westus"),
                analysisSku: new AnalysisResourceSku("S1")
                {
                    Tier = AnalysisSkuTier.Standard,
                    Capacity = 1
                },
                state: State);

        protected override Task<AnalysisServerData> GetServerDataAsync(CancellationToken cancellationToken)
            => Task.FromResult(GetServerData(cancellationToken));

        protected override Operation ResumeServer(WaitUntil waitUntil, CancellationToken cancellationToken)
        {
            Operations.Add("resume");
            return CompletedOperation();
        }

        protected override Task<Operation> ResumeServerAsync(WaitUntil waitUntil, CancellationToken cancellationToken)
        {
            Operations.Add("resume");
            return Task.FromResult(CompletedOperation());
        }

        protected override Task<Operation> SuspendServerAsync(WaitUntil waitUntil, CancellationToken cancellationToken)
        {
            Operations.Add("suspend");
            return Task.FromResult(CompletedOperation());
        }

        protected override Task<Operation> UpdateServerAsync(
            WaitUntil waitUntil,
            AnalysisServerPatch patch,
            CancellationToken cancellationToken)
        {
            Operations.Add($"scale {patch.Sku.Name}");
            return Task.FromResult(CompletedOperation());
        }

        private static Operation CompletedOperation()
            => Mock.Of<Operation>(operation => operation.HasCompleted);
    }

    [Fact]
    public void EnsureAvailable_NeverStartsTheServer()
    {
        var manager = CreateManager();

        manager.EnsureAvailable();

        manager.Operations.Should().BeEmpty();
    }

    /// <summary>
    /// Analysis Services calls a running server "Succeeded"; callers read one vocabulary, and in
    /// that one it is "Active".
    /// </summary>
    [Fact]
    public void GetServer_ReportsARunningServerAsActive()
    {
        var details = CreateManager().GetServer();

        details.Name.Should().Be("server-name");
        details.State.Should().Be(AnalysisServerState.Active);
        details.IsOnline.Should().BeTrue();
        details.Tier.Should().Be("Standard S1 (1 instance)");
    }

    [Fact]
    public async Task GetServerAsync_LeavesEveryOtherStateAsAnalysisServicesNamesIt()
    {
        var details = await CreateManager(AnalysisState.Paused).GetServerAsync();

        details.State.Should().Be(AnalysisServerState.Paused);
        details.IsOnline.Should().BeFalse();
    }

    [Fact]
    public void IsActive_FollowsTheServerState()
    {
        CreateManager().IsActive().Should().BeTrue();
        CreateManager(AnalysisState.Paused).IsActive().Should().BeFalse();
    }

    /// <summary>
    /// This manager is only built for <see cref="AnalysisServerType.AzureAnalysisServices"/>, so it no
    /// longer re-checks the data source - the subscription and resource group hosting the server are
    /// the whole question.
    /// </summary>
    [Fact]
    public void IsManageable_RequiresTheSubscriptionAndResourceGroupHostingTheServer()
    {
        var manager = new AnalysisServerManager(
            CreateConnection(AzureConnectionString, new AzureResource
            {
                TenantId = "tenant-id",
                SubscriptionId = "subscription-id",
                ResourceGroupName = "resource-group"
            }));

        manager.IsManageable.Should().BeTrue();
    }

    /// <summary>
    /// The server name comes from the data source, so naming one in settings is not what makes the
    /// resource reachable - the subscription and resource group are.
    /// </summary>
    [Fact]
    public void IsConfigured_WithoutSubscriptionCoordinates_IsFalse()
    {
        var manager = new AnalysisServerManager(
            CreateConnection(AzureConnectionString, new AzureResource { TenantId = "tenant-id" }));

        manager.IsManageable.Should().BeFalse();
    }

    [Fact]
    public void CachesPerServer()
    {
        var site = new AnalysisServerManager(CreateConnection(AzureConnectionString));
        var etl = new AnalysisServerManager(CreateConnection(AzureConnectionString.Replace("server-name", "etl-server")));
        var siteAgain = new AnalysisServerManager(CreateConnection(AzureConnectionString));

        site.ServerDataCacheKey.Should().NotBe(etl.ServerDataCacheKey);
        siteAgain.ServerDataCacheKey.Should().Be(site.ServerDataCacheKey);
    }

    [Fact]
    public async Task ManagedOperations_WhenNotConfigured_FailClearly()
    {
        var manager = new AnalysisServerManager(CreateConnection(LocalConnectionString));

        Func<Task> startAsync = async () => await manager.StartAsync();
        Func<Task> pauseAsync = async () => await manager.PauseAsync();
        Func<Task> getServerAsync = async () => await manager.GetServerAsync();

        manager.IsActive().Should().BeFalse();
        manager.Invoking(x => x.Start())
            .Should().Throw<InvalidOperationException>()
            .WithMessage(AnalysisServerManager.NotManageableMessage);
        await startAsync.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage(AnalysisServerManager.NotManageableMessage);
        await pauseAsync.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage(AnalysisServerManager.NotManageableMessage);
        await getServerAsync.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage(AnalysisServerManager.NotManageableMessage);
    }

    /// <summary>
    /// A SKU change is applied in place, so asking for one with a shutdown does not stop the server
    /// first - unlike a Fabric capacity, which rejects the change while running.
    /// </summary>
    [Fact]
    public async Task ScaleAsync_WithShutdown_StillScalesInPlace()
    {
        var manager = CreateManager();

        var result = await manager.ScaleAsync("S2", withShutdown: true);

        result.Should().BeTrue();
        manager.Operations.Should().Equal("scale S2");
    }

    [Fact]
    public async Task ScaleAsync_WithoutATier_SaysSo()
    {
        var manager = CreateManager();

        Func<Task> scaleAsync = async () => await manager.ScaleAsync(" ", withShutdown: false);

        await scaleAsync.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task StartAsync_ReportsProgressBeforeTheServerIsUp()
    {
        var manager = CreateManager(AnalysisState.Paused);
        var reported = new List<string>();

        var result = await manager.StartAsync(() =>
        {
            reported.Add("starting");
            return Task.CompletedTask;
        });

        result.Should().BeTrue();
        reported.Should().Equal("starting");
        manager.Operations.Should().Equal("resume");
    }

    [Fact]
    public async Task PauseAsync_SuspendsTheServer()
    {
        var manager = CreateManager();

        var result = await manager.PauseAsync();

        result.Should().BeTrue();
        manager.Operations.Should().Equal("suspend");
    }

    private static AzureResource AzureResourceCoordinates() => new()
    {
        TenantId = "tenant-id",
        SubscriptionId = "subscription-id",
        ResourceGroupName = "resource-group"
    };

    private static SsasConnection CreateConnection(string connectionString, AzureResource? azure = null, AnalysisServerType provider = AnalysisServerType.AzureAnalysisServices)
    {
        var connection = new SsasConnection(new AzureTokenCredentialService(), provider);
        connection.UsingConnectionString(connectionString, azure ?? new AzureResource { TenantId = "tenant-id" });

        return connection;
    }

    // Managers for the same server share one cache, so each test names its own server to keep its state to itself.
    private static TestAnalysisServerManager CreateManager(AnalysisState? state = null)
        => new(AzureConnectionString.Replace("server-name", $"server-{Guid.NewGuid():N}"), AzureResourceCoordinates())
        {
            State = state ?? AnalysisState.Succeeded
        };
}
