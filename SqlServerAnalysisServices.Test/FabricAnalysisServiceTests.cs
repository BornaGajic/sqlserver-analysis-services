using Azure;
using Azure.Core;
using Azure.ResourceManager.Fabric;
using Azure.ResourceManager.Fabric.Models;
using AwesomeAssertions;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Service;
using SqlServerAnalysisServices.Settings;
using Xunit;

namespace SqlServerAnalysisServices.Test;

/// <summary>
/// The Fabric half of the split: what is running comes from the Power BI service rather than the server's DMVs, and the
/// capacity behind the endpoint is what starts, pauses and scales.
/// </summary>
public class FabricAnalysisServiceTests
{
    private const string FabricConnectionString = "Provider=MSOLAP.8;Data Source=powerbi://api.powerbi.com/v1.0/myorg/workspace";

    private static readonly AzureResource ManageableResource = new()
    {
        SubscriptionId = "subscription-id",
        ResourceGroupName = "resource-group",
        ResourceName = "capacity-name",
        TenantId = "tenant-id",
        ClientId = "client-id",
        ClientSecret = "client-secret"
    };

    private sealed class TestFabricAnalysisService(
        SsasConnection connection,
        IAnalysisServerManager server,
        IReadOnlyList<FabricRefreshStatus> refreshables
    ) : FabricAnalysisService(connection, server)
    {
        public int GetRefreshStatusesCalls { get; private set; }

        protected internal override IReadOnlyList<FabricRefreshStatus> GetRefreshStatuses(CancellationToken cancellation = default)
        {
            GetRefreshStatusesCalls++;
            return refreshables;
        }
    }

    private sealed class TestFabricCapacityManager(FabricResourceState state, bool manageable = true)
        : FabricCapacityManager(CreateConnection())
    {
        public int PauseAsyncCalls { get; private set; }
        public int StartAsyncCalls { get; private set; }

        public override bool IsManageable => manageable;

        public override ValueTask<FabricCapacityData> GetCapacityDataAsync(CancellationToken cancellation = default)
            => ValueTask.FromResult(CreateCapacityData(state));

        public override Task<bool> PauseAsync(Func<Task>? onStarted = null, CancellationToken cancellationToken = default)
        {
            PauseAsyncCalls++;
            return Task.FromResult(true);
        }

        public override Task<bool> StartAsync(Func<Task>? onStarted = null, CancellationToken cancellationToken = default)
        {
            StartAsyncCalls++;
            return Task.FromResult(true);
        }
    }

    [Fact]
    public void T01_CancelProcessing_ThrowsNotSupported()
    {
        var ssas = CreateService(new TestFabricCapacityManager(FabricResourceState.Active, manageable: false));

        ssas.Invoking(x => x.CancelProcessing("client-dataset")).Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void T02_IsProcessing_WhenNoRefreshIsInProgress_ReturnsFalse()
    {
        var ssas = CreateService(
            new TestFabricCapacityManager(FabricResourceState.Active, manageable: false),
            new FabricRefreshStatus("client-dataset", "Completed")
        );

        ssas.IsProcessing("client-dataset", TestContext.Current.CancellationToken).Should().BeFalse();
        ssas.GetRefreshStatusesCalls.Should().Be(1);
    }

    [Fact]
    public void T03_IsProcessing_WhenTheDatasetsRefreshIsInProgress_ReturnsTrue()
    {
        var ssas = CreateService(
            new TestFabricCapacityManager(FabricResourceState.Active, manageable: false),
            new FabricRefreshStatus("other-dataset", "Completed"),
            new FabricRefreshStatus("client-dataset", "Unknown")
        );

        ssas.IsProcessing("client-dataset", TestContext.Current.CancellationToken).Should().BeTrue();
    }

    [Fact]
    public void T04_IsProcessing_IgnoresAnInProgressRefreshOfAnotherDataset()
    {
        var ssas = CreateService(
            new TestFabricCapacityManager(FabricResourceState.Active, manageable: false),
            new FabricRefreshStatus("other-dataset", "Unknown")
        );

        ssas.IsProcessing("client-dataset", TestContext.Current.CancellationToken).Should().BeFalse();
    }

    [Fact]
    public async Task T05_GetServerDetailsAsync_WhenTheCapacityIsManageable_ReturnsItsDetails()
    {
        var ssas = CreateService(new TestFabricCapacityManager(FabricResourceState.Active));

        var details = await ssas.GetServerDetailsAsync(TestContext.Current.CancellationToken);

        details.Name.Should().Be("capacity-name");
        details.State.Should().Be(AnalysisServerState.Active);
        details.IsOnline.Should().BeTrue();
        details.Location.Should().Be("westus");
        details.Tier.Should().Be("Fabric F64");
        details.Sku.Should().Be("F64");
        details.Administrators.Should().Equal("admin@example.com");
    }

    [Fact]
    public async Task T06_StartServerAsync_WhenTheCapacityIsManageable_ResumesIt()
    {
        var manager = new TestFabricCapacityManager(FabricResourceState.Suspended);
        var ssas = CreateService(manager);

        var result = await ssas.StartServerAsync(TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        manager.StartAsyncCalls.Should().Be(1);
    }

    [Fact]
    public async Task T07_StartServerAsync_WhenNothingIsManageable_ReportsFailureInsteadOfThrowing()
    {
        var manager = new TestFabricCapacityManager(FabricResourceState.Suspended, manageable: false);
        var ssas = CreateService(manager);

        var result = await ssas.StartServerAsync(TestContext.Current.CancellationToken);

        result.Should().BeFalse();
        manager.StartAsyncCalls.Should().Be(0);
    }

    /// <summary>
    /// A suspended capacity is not asked what it is refreshing: the question would open a connection, and that would resume
    /// the capacity this call is about to pause.
    /// </summary>
    [Fact]
    public async Task T08_PauseServerAsync_WhenTheCapacityIsAlreadySuspended_DoesNotReadRefreshStatuses()
    {
        var manager = new TestFabricCapacityManager(FabricResourceState.Suspended);
        var ssas = CreateService(manager);

        var result = await ssas.PauseServerAsync(TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        manager.PauseAsyncCalls.Should().Be(1);
        ssas.GetRefreshStatusesCalls.Should().Be(0);
    }

    [Fact]
    public async Task T09_PauseServerAsync_WhileARefreshIsRunning_Refuses()
    {
        var manager = new TestFabricCapacityManager(FabricResourceState.Active);
        var ssas = CreateService(manager, new FabricRefreshStatus("client-dataset", "Unknown"));

        var pausing = () => ssas.PauseServerAsync(TestContext.Current.CancellationToken);

        await pausing.Should().ThrowAsync<Exception>().WithMessage("*being processed*");
        manager.PauseAsyncCalls.Should().Be(0);
    }

    [Fact]
    public async Task T10_ScaleAsync_WithoutASupportedTier_IsNotAllowedAndDoesNotThrow()
    {
        var ssas = CreateService(new TestFabricCapacityManager(FabricResourceState.Active));

        (await ssas.ScaleAsync("", withShutdown: false, TestContext.Current.CancellationToken)).Should().BeFalse();
        (await ssas.ScaleAsync("S1", withShutdown: false, TestContext.Current.CancellationToken)).Should().BeFalse();
    }

    private static TestFabricAnalysisService CreateService(FabricCapacityManager manager, params FabricRefreshStatus[] refreshables)
        => new(CreateConnection(), manager, refreshables);

    private static SsasConnection CreateConnection()
        => new SsasConnection(new AzureTokenCredentialService(), AnalysisServerType.Fabric)
            .UsingConnectionString(FabricConnectionString, ManageableResource);

    private static FabricCapacityData CreateCapacityData(FabricResourceState state)
        => ArmFabricModelFactory.FabricCapacityData(
            id: new ResourceIdentifier("/subscriptions/subscription-id/resourceGroups/resource-group/providers/Microsoft.Fabric/capacities/capacity-name"),
            name: "capacity-name",
            resourceType: new ResourceType("Microsoft.Fabric/capacities"),
            systemData: null,
            tags: null,
            location: new AzureLocation("westus"),
            properties: ArmFabricModelFactory.FabricCapacityProperties(
                provisioningState: null,
                state: state,
                administrationMembers: ["admin@example.com"]),
            sku: new FabricSku("F64", FabricSkuTier.Fabric));
}
