using Microsoft.AnalysisServices.Tabular;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using AwesomeAssertions;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Service;
using SqlServerAnalysisServices.Settings;
using Xunit;

namespace SqlServerAnalysisServices.Test;

public class SsasXmlaDispatchTests
{
    [Theory]
    [InlineData(AnalysisServerType.AzureAnalysisServices, "cloud")]
    [InlineData(AnalysisServerType.SqlServerAnalysisServices, "sdk")]
    public async Task SendXmlaRequestAsync_OnAnalysisServices_RoutesByProvider(AnalysisServerType provider, string expectedResult)
    {
        var ssas = new DispatchTrackingClassicSsas(provider);

        var result = await ssas.SendXmlaRequestAsync(new XmlaSoapRequest
        {
            Request = "<Envelope />"
        }, TestContext.Current.CancellationToken);

        result.Should().Be(expectedResult);
        ssas.CloudRequestCalls.Should().Be(expectedResult == "cloud" ? 1 : 0);
        ssas.SdkRequestCalls.Should().Be(expectedResult == "sdk" ? 1 : 0);
    }

    /// <summary>
    /// A Fabric endpoint has no second route to choose between: the SDK's own transport is the only one
    /// that speaks to it.
    /// </summary>
    [Fact]
    public async Task SendXmlaRequestAsync_OnFabric_AlwaysUsesTheSdk()
    {
        var ssas = new DispatchTrackingFabricSsas("Provider=MSOLAP.8;Data Source=powerbi://api.powerbi.com/v1.0/myorg/workspace");

        var result = await ssas.SendXmlaRequestAsync(new XmlaSoapRequest
        {
            Request = "<Envelope />"
        });

        result.Should().Be("sdk");
        ssas.SdkRequestCalls.Should().Be(1);
    }

    [Fact]
    public async Task SendXmlaRequestAsync_SendsTheRequestInItsIdentity()
    {
        var ssas = new DispatchTrackingFabricSsas("Provider=MSOLAP.8;Data Source=powerbi://api.powerbi.com/v1.0/myorg/workspace");

        await ssas.SendXmlaRequestAsync(new XmlaSoapRequest
        {
            Request = """<Execute xmlns="urn:schemas-microsoft-com:xml-analysis"><Properties /></Execute>""",
            Settings = new XmlaSoapSettings { Identity = AnalysisServiceIdentity.InRoles(["SalesReader"], "user@example.com") }
        });

        ssas.SentRequest.Request.Should().Contain("<Roles>SalesReader</Roles>").And.Contain("<CustomData>user@example.com</CustomData>");
    }

    [Fact]
    public async Task SendXmlaRequestAsync_RefusesARequestItsIdentityCannotBeAppliedTo()
    {
        var ssas = new DispatchTrackingFabricSsas("Provider=MSOLAP.8;Data Source=powerbi://api.powerbi.com/v1.0/myorg/workspace");

        var sending = async () => await ssas.SendXmlaRequestAsync(new XmlaSoapRequest
        {
            Request = "<Envelope />",
            Settings = new XmlaSoapSettings { Identity = AnalysisServiceIdentity.InRoles(["SalesReader"], "user@example.com") }
        });

        await sending.Should().ThrowAsync<ArgumentException>();
        ssas.SdkRequestCalls.Should().Be(0);
    }

    /// <summary>
    /// Stands in for the parts of the engine that need a live endpoint. Only the server handed to the
    /// dispatch matters here, and an unconnected one is enough for that.
    /// </summary>
    private sealed class DisconnectedEngine : AnalysisEngine
    {
        public DisconnectedEngine(SsasConnection connection)
            : base(connection, Mock.Of<IAnalysisServerManager>(), (_, _) => false, NullLogger.Instance)
        {
        }

        internal override Server GetServer(bool propertiesOnly = false) => new();
    }

    private sealed class DispatchTrackingClassicSsas : ClassicAnalysisService
    {
        public DispatchTrackingClassicSsas(AnalysisServerType provider)
            : this(provider, CreateConnection("Provider=MSOLAP.8;Data Source=localhost"))
        {
        }

        private DispatchTrackingClassicSsas(AnalysisServerType provider, SsasConnection connection)
            : base(provider, Mock.Of<IAnalysisServerManager>(), new DisconnectedEngine(connection))
        {
        }

        public int CloudRequestCalls { get; private set; }
        public int SdkRequestCalls { get; private set; }

        protected internal override Task<string> SendCloudXmlaRequestAsync(
            Server server,
            XmlaSoapRequest request,
            CancellationToken cancellationToken = default)
        {
            CloudRequestCalls++;
            return Task.FromResult("cloud");
        }

        protected internal override string SendXmlaRequestViaSdk(
            Server server,
            XmlaSoapRequest request,
            CancellationToken cancellationToken = default)
        {
            SdkRequestCalls++;
            return "sdk";
        }
    }

    private sealed class DispatchTrackingFabricSsas : FabricAnalysisService
    {
        public DispatchTrackingFabricSsas(string connectionString)
            : this(CreateConnection(connectionString))
        {
        }

        private DispatchTrackingFabricSsas(SsasConnection connection)
            : base(connection, Mock.Of<IAnalysisServerManager>(), new DisconnectedEngine(connection))
        {
        }

        public int SdkRequestCalls { get; private set; }
        public XmlaSoapRequest SentRequest { get; private set; }

        protected internal override string SendXmlaRequestViaSdk(
            Server server,
            XmlaSoapRequest request,
            CancellationToken cancellationToken = default)
        {
            SdkRequestCalls++;
            SentRequest = request;
            return "sdk";
        }
    }

    private static SsasConnection CreateConnection(string connectionString, AnalysisServerType provider = AnalysisServerType.SqlServerAnalysisServices)
    {
        var connection = new SsasConnection(new AzureTokenCredentialService(), provider);
        connection.UsingConnectionString(connectionString, new AzureResource
        {
            TenantId = "tenant-id"
        });

        return connection;
    }
}
