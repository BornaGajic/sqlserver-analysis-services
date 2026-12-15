using AwesomeAssertions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Service;
using Xunit;

namespace SqlServerAnalysisServices.Test;

public class AnalysisServiceIdentityTests
{
    private const string ConfiguredConnectionString = "Provider=MSOLAP.8;Data Source=powerbi://api.powerbi.com/v1.0/myorg/workspace;Initial Catalog=Sales";

    public static TheoryData<string[]> RoleListsNamingNoRole => new(null, [], [""], ["SalesReader", " "]);

    [Theory]
    [MemberData(nameof(RoleListsNamingNoRole))]
    public void T01_InRoles_RefusesAListThatNamesNoRole(string[] roles)
    {
        var creating = () => AnalysisServiceIdentity.InRoles(roles, "user@example.com");

        creating.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void T02_AsUser_IsNoIdentityWithoutAUser(string userName) => AnalysisServiceIdentity.AsUser(userName).Should().BeNull();

    public static TheoryData<DaxQuerySettings> SettingsWithoutRoles => new(
        null,
        new DaxQuerySettings { Database = "Inventory" },
        new DaxQuerySettings { Database = "Inventory", Identity = AnalysisServiceIdentity.AsUser("user@example.com") }
    );

    [Theory]
    [MemberData(nameof(SettingsWithoutRoles))]
    public void T03_QueryConnectionString_KeepsTheConfiguredStringWithoutRoles(DaxQuerySettings querySettings) =>
        AnalysisEngine.QueryConnectionString(ConfiguredConnectionString, querySettings).Should().Be(ConfiguredConnectionString);

    [Fact]
    public void T04_QueryConnectionString_OpensInTheRolesWithTheCustomDataOnTheQuerysDatabase()
    {
        var querySettings = new DaxQuerySettings
        {
            Database = "Inventory",
            Identity = AnalysisServiceIdentity.InRoles(["SalesReader", "RegionReader"], "user@example.com")
        };

        var connection = new OlapConnectionStringBuilder(AnalysisEngine.QueryConnectionString(ConfiguredConnectionString, querySettings));

        connection["Roles"].Should().Be("SalesReader,RegionReader");
        connection["CustomData"].Should().Be("user@example.com");
        connection.InitialCatalog.Should().Be("Inventory");
        connection.DataSource.Should().Be("powerbi://api.powerbi.com/v1.0/myorg/workspace");
    }

    [Fact]
    public void T05_QueryConnectionString_LeavesOutWhatTheQueryDoesNotName()
    {
        var querySettings = new DaxQuerySettings { Identity = AnalysisServiceIdentity.InRoles(["SalesReader"], null) };

        var connection = new OlapConnectionStringBuilder(AnalysisEngine.QueryConnectionString(ConfiguredConnectionString, querySettings));

        connection.ContainsKey("CustomData").Should().BeFalse();
        connection.InitialCatalog.Should().Be("Sales");
    }
}
