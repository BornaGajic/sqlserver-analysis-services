using Azure;
using Azure.Core;
using Azure.ResourceManager;
using Azure.ResourceManager.Fabric;
using Azure.ResourceManager.Fabric.Models;
using AwesomeAssertions;
using Microsoft.Extensions.Options;
using Moq;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Service;
using SqlServerAnalysisServices.Settings;
using Xunit;

namespace SqlServerAnalysisServices.Test;

public class FabricCapacityManagerTests
{
    private static AzureResource ManageableResource(string name = "capacity-name") => new()
    {
        SubscriptionId = "subscription-id",
        ResourceGroupName = "resource-group",
        ResourceName = name,
        TenantId = "tenant-id",
        ClientId = "client-id",
        ClientSecret = "client-secret"
    };

    // No resource at all is an instance we do not host; anything else is a Fabric capacity.
    private static SsasConnection Connection(AzureResource? azure) => azure is null
        ? new SsasConnection(new AzureTokenCredentialService(), AnalysisServerType.SqlServerAnalysisServices)
            .UsingConnectionString("Provider=MSOLAP.8;Data Source=localhost", null)
        : new SsasConnection(new AzureTokenCredentialService(), AnalysisServerType.Fabric)
            .UsingConnectionString("Provider=MSOLAP.8;Data Source=powerbi://api.powerbi.com/v1.0/myorg/workspace", azure);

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

    // Capacity operations in the order the manager issued them, so the shutdown sequence is observable without a live capacity.
    private sealed class TestFabricCapacityManager(FabricResourceState state, bool manageable = true)
        : FabricCapacityManager(Connection(ManageableResource()))
    {
        public override bool IsManageable => manageable;
        public int IsActiveCalls { get; private set; }
        public int StartCalls { get; private set; }
        public List<string> Operations { get; } = [];

        public override FabricCapacityData GetCapacityData(CancellationToken cancellation = default)
            => CreateCapacityData(state);

        public override ValueTask<FabricCapacityData> GetCapacityDataAsync(CancellationToken cancellation = default)
            => ValueTask.FromResult(CreateCapacityData(state));

        public override bool IsActive(CancellationToken cancellationToken = default)
        {
            IsActiveCalls++;
            return base.IsActive(cancellationToken);
        }

        public override bool Start(Action? onStarted = null, CancellationToken cancellationToken = default)
        {
            StartCalls++;
            return true;
        }

        protected override Task<ArmOperation> ResumeCapacityAsync(WaitUntil waitUntil, CancellationToken cancellationToken)
        {
            Operations.Add("resume");
            return Task.FromResult(Mock.Of<ArmOperation>(operation => operation.HasCompleted));
        }

        protected override Task<ArmOperation> SuspendCapacityAsync(WaitUntil waitUntil, CancellationToken cancellationToken)
        {
            Operations.Add("suspend");
            return Task.FromResult(Mock.Of<ArmOperation>(operation => operation.HasCompleted));
        }

        protected override Task<ArmOperation<FabricCapacityResource>> UpdateCapacityAsync(
            WaitUntil waitUntil,
            FabricCapacityPatch patch,
            CancellationToken cancellationToken)
        {
            Operations.Add($"scale {patch.Sku.Name}");
            return Task.FromResult(Mock.Of<ArmOperation<FabricCapacityResource>>(operation => operation.HasCompleted));
        }
    }

    // A paused capacity whose resume Azure refuses with the given status, as it does for an identity with Reader only.
    private sealed class RefusingFabricCapacityManager(int status)
        : FabricCapacityManager(Connection(ManageableResource("shared-capacity")))
    {
        public override FabricCapacityData GetCapacityData(CancellationToken cancellation = default)
            => CreateCapacityData(FabricResourceState.Paused);

        public override ValueTask<FabricCapacityData> GetCapacityDataAsync(CancellationToken cancellation = default)
            => ValueTask.FromResult(CreateCapacityData(FabricResourceState.Paused));

        protected override ArmOperation ResumeCapacity(WaitUntil waitUntil, CancellationToken cancellationToken)
            => throw Refusal();

        protected override Task<ArmOperation> ResumeCapacityAsync(WaitUntil waitUntil, CancellationToken cancellationToken)
            => Task.FromException<ArmOperation>(Refusal());

        private RequestFailedException Refusal()
            => new(status, "The client does not have authorization to perform action 'Microsoft.Fabric/capacities/resume/action'.");
    }

    [Fact]
    public async Task T01_WhenAzureRefusesTheResume_SaysThisEnvironmentIsNotAllowed()
    {
        var manager = new RefusingFabricCapacityManager(403);
        const string message = "This environment is not allowed to resume the Fabric capacity 'shared-capacity'*";

        manager.Invoking(capacity => capacity.Start(cancellationToken: TestContext.Current.CancellationToken))
            .Should().Throw<AnalysisServerNotAllowedException>().WithMessage(message).WithInnerException<RequestFailedException>();
        await manager.Awaiting(capacity => capacity.StartAsync(cancellationToken: TestContext.Current.CancellationToken))
            .Should().ThrowAsync<AnalysisServerNotAllowedException>().WithMessage(message);
    }

    [Fact]
    public async Task T02_WhenAzureFailsTheResumeOtherwise_PassesTheErrorOn()
    {
        var manager = new RefusingFabricCapacityManager(500);

        manager.Invoking(capacity => capacity.Start(cancellationToken: TestContext.Current.CancellationToken))
            .Should().Throw<RequestFailedException>();
        await manager.Awaiting(capacity => capacity.StartAsync(cancellationToken: TestContext.Current.CancellationToken))
            .Should().ThrowAsync<RequestFailedException>();
    }

    [Fact]
    public void T03_EnsureAvailable_WhenCapacityIsInactive_ResumesIt()
    {
        var manager = new TestFabricCapacityManager(FabricResourceState.Paused);

        manager.EnsureAvailable(TestContext.Current.CancellationToken);

        manager.IsActiveCalls.Should().Be(1);
        manager.StartCalls.Should().Be(1);
    }

    [Fact]
    public void T04_EnsureAvailable_WhenCapacityIsRunning_LeavesItAlone()
    {
        var manager = new TestFabricCapacityManager(FabricResourceState.Active);

        manager.EnsureAvailable(TestContext.Current.CancellationToken);

        manager.IsActiveCalls.Should().Be(1);
        manager.StartCalls.Should().Be(0);
    }

    [Fact]
    public void T05_EnsureAvailable_WhenNotManageable_DoesNotCheckOrResumeIt()
    {
        var manager = new TestFabricCapacityManager(FabricResourceState.Paused, manageable: false);

        manager.EnsureAvailable(TestContext.Current.CancellationToken);

        manager.IsActiveCalls.Should().Be(0);
        manager.StartCalls.Should().Be(0);
    }

    [Fact]
    public async Task T06_ScaleAsync_WithoutShutdown_ScalesInPlace()
    {
        var manager = new TestFabricCapacityManager(FabricResourceState.Suspended);

        var result = await manager.ScaleAsync("F8", cancellationToken: TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        manager.Operations.Should().Equal("scale F8");
    }

    [Fact]
    public async Task T07_ScaleAsync_WithShutdownOnAnAlreadySuspendedCapacity_ScalesWithoutResumingIt()
    {
        var manager = new TestFabricCapacityManager(FabricResourceState.Suspended);

        var result = await manager.ScaleAsync("F8", withShutdown: true, cancellationToken: TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        manager.Operations.Should().Equal("scale F8");
    }

    [Fact]
    public async Task T08_ScaleAsync_WithShutdownOnARunningCapacity_SuspendsScalesThenResumes()
    {
        var manager = new TestFabricCapacityManager(FabricResourceState.Active);

        var result = await manager.ScaleAsync("F8", withShutdown: true, cancellationToken: TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        manager.Operations.Should().Equal("suspend", "scale F8", "resume");
    }

    [Fact]
    public async Task T09_ScaleAsync_WithShutdown_StillResumesWhenTheCallerCancelsMidScale()
    {
        var manager = new CancellingScaleManager();
        using var cancellation = new CancellationTokenSource();
        manager.CancelOnScale = cancellation;

        var scaling = () => manager.ScaleAsync("F8", withShutdown: true, cancellationToken: cancellation.Token);

        await scaling.Should().ThrowAsync<OperationCanceledException>();
        manager.Operations.Should().Equal("suspend", "scale F8", "resume");
    }

    private sealed class CancellingScaleManager : FabricCapacityManager
    {
        public CancellingScaleManager() : base(Connection(ManageableResource()))
        {
        }

        public CancellationTokenSource? CancelOnScale { get; set; }
        public List<string> Operations { get; } = [];

        public override FabricCapacityData GetCapacityData(CancellationToken cancellation = default)
            => CreateCapacityData(FabricResourceState.Active);

        public override ValueTask<FabricCapacityData> GetCapacityDataAsync(CancellationToken cancellation = default)
            => ValueTask.FromResult(CreateCapacityData(FabricResourceState.Active));

        protected override Task<ArmOperation> ResumeCapacityAsync(WaitUntil waitUntil, CancellationToken cancellationToken)
        {
            Operations.Add("resume");
            return Task.FromResult(Mock.Of<ArmOperation>(operation => operation.HasCompleted));
        }

        protected override Task<ArmOperation> SuspendCapacityAsync(WaitUntil waitUntil, CancellationToken cancellationToken)
        {
            Operations.Add("suspend");
            return Task.FromResult(Mock.Of<ArmOperation>(operation => operation.HasCompleted));
        }

        protected override Task<ArmOperation<FabricCapacityResource>> UpdateCapacityAsync(
            WaitUntil waitUntil,
            FabricCapacityPatch patch,
            CancellationToken cancellationToken)
        {
            Operations.Add($"scale {patch.Sku.Name}");
            CancelOnScale!.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Mock.Of<ArmOperation<FabricCapacityResource>>());
        }
    }

    [Theory]
    [InlineData("F2", true)]
    [InlineData("F2048", true)]
    [InlineData("S1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void T10_IsSkuSupported_AcceptsOnlyTheFSeries(string? skuTier, bool expected)
        => new FabricCapacityManager(Connection(ManageableResource())).IsSkuSupported(skuTier!).Should().Be(expected);

    [Fact]
    public void T11_IsManageable_NeedsCoordinatesAndAnIdentity()
    {
        new FabricCapacityManager(Connection(ManageableResource())).IsManageable.Should().BeTrue();
        new FabricCapacityManager(Connection(ManageableResource() with { ClientSecret = null })).IsManageable.Should().BeFalse();
        new FabricCapacityManager(Connection(null)).IsManageable.Should().BeFalse();
    }

    [Fact]
    public void T12_CachesPerCapacity()
    {
        var site = new FabricCapacityManager(Connection(ManageableResource("site-capacity")));
        var etl = new FabricCapacityManager(Connection(ManageableResource("etl-capacity")));
        var siteAgain = new FabricCapacityManager(Connection(ManageableResource("site-capacity")));

        site.CapacityCacheKey.Should().NotBe(etl.CapacityCacheKey);
        siteAgain.CapacityCacheKey.Should().Be(site.CapacityCacheKey);
    }

    [Fact]
    public async Task T13_GetServerAsync_MapsTheCapacityAndNamesItsSku()
    {
        var manager = new TestFabricCapacityManager(FabricResourceState.Active);

        var server = await manager.GetServerAsync(TestContext.Current.CancellationToken);

        server.Sku.Should().Be("F64");
        server.State.Should().Be(AnalysisServerState.Active);
        server.IsOnline.Should().BeTrue();
    }
}
