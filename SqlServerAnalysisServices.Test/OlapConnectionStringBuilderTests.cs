using AwesomeAssertions;
using Xunit;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Service;

namespace SqlServerAnalysisServices.Test;

/// <summary>
/// The builder exists for the synonyms: MSOLAP reads <c>UID</c>/<c>User ID</c> as one setting and
/// <c>PWD</c>/<c>Password</c> as another, where the base builder sees four unrelated keys.
/// </summary>
public class OlapConnectionStringBuilderTests
{
    [Theory]
    [InlineData("Provider=MSOLAP.8;Data Source=localhost;UID=bob;PWD=secret")]
    [InlineData("Provider=MSOLAP.8;Data Source=localhost;User ID=bob;Password=secret")]
    public void Reads_EitherFormOfTheCredentialKeys(string connectionString)
    {
        var builder = new OlapConnectionStringBuilder(connectionString);

        builder.UserId.Should().Be("bob");
        builder.Password.Should().Be("secret");
    }

    [Theory]
    [InlineData("Data Source=localhost;Catalog=SalesDb")]
    [InlineData("Data Source=localhost;Database=SalesDb")]
    [InlineData("Data Source=localhost;Initial Catalog=SalesDb")]
    public void Reads_AnyFormOfTheCatalogKey(string connectionString)
    {
        new OlapConnectionStringBuilder(connectionString).InitialCatalog.Should().Be("SalesDb");
    }

    [Fact]
    public void Reads_ServerAsTheDataSource()
    {
        new OlapConnectionStringBuilder("Server=localhost").DataSource.Should().Be("localhost");
    }

    /// <summary>
    /// Folded on parse, so a connection string written with an alias stores it under one name and the
    /// indexer agrees with the property.
    /// </summary>
    [Fact]
    public void Parsing_FoldsAnAliasOntoItsCanonicalKey()
    {
        var builder = new OlapConnectionStringBuilder("Server=localhost;UID=bob");

        builder["Server"].Should().Be("localhost");
        builder["Data Source"].Should().Be("localhost");
        builder.ConnectionString.Should().ContainEquivalentOf("Data Source=localhost");
        builder.ConnectionString.Should().NotContainEquivalentOf("Server=");
        builder.ConnectionString.Should().NotContainEquivalentOf("UID=");
    }

    /// <summary>
    /// Settings this builder does not model stay exactly as written - it normalises the few it knows,
    /// it does not police the rest.
    /// </summary>
    [Fact]
    public void Passes_UnmodelledSettingsThrough()
    {
        var builder = new OlapConnectionStringBuilder("Data Source=localhost;Packet Size=4096;Roles=Reader");

        builder["Packet Size"].Should().Be("4096");
        builder["Roles"].Should().Be("Reader");
        builder.ConnectionString.Should().ContainEquivalentOf("Roles=Reader");
    }

    /// <summary>
    /// Different levels, not synonyms: the catalog is the database, the cube an object inside it.
    /// </summary>
    [Fact]
    public void Catalog_AndCube_AreSeparateSettings()
    {
        var builder = new OlapConnectionStringBuilder("Data Source=localhost;Initial Catalog=SalesDb;Cube=SalesCube");

        builder.InitialCatalog.Should().Be("SalesDb");
        builder.Cube.Should().Be("SalesCube");
    }

    /// <summary>
    /// The case the base builder gets wrong: setting one form while the other is present leaves the
    /// connection carrying two values for one setting.
    /// </summary>
    [Fact]
    public void Writing_ReplacesTheSynonymRatherThanAddingToIt()
    {
        var builder = new OlapConnectionStringBuilder("Data Source=localhost;UID=from-config;PWD=from-config")
        {
            UserId = "from-credential",
            Password = "from-credential"
        };

        builder.UserId.Should().Be("from-credential");
        builder.Password.Should().Be("from-credential");
        builder.ConnectionString.Should().NotContain("from-config");

        // One key per setting: the serialised form carries the canonical spelling only. Compared
        // case-insensitively because DbConnectionStringBuilder lowercases keys on the way out.
        builder.ConnectionString.Should().ContainEquivalentOf("User ID=from-credential");
        builder.ConnectionString.Should().NotContainEquivalentOf("UID=");
        builder.ConnectionString.Should().NotContainEquivalentOf("PWD=");
    }

    [Fact]
    public void Writing_ABlankValue_RemovesTheKeyEntirely()
    {
        var builder = new OlapConnectionStringBuilder("Data Source=localhost;PWD=secret")
        {
            Password = null
        };

        builder.Password.Should().BeNull();
        builder.ConnectionString.Should().NotContain("secret");
    }

    /// <summary>
    /// Strings Excel and Power BI actually emit. The builder models a handful of settings and must carry
    /// the rest through untouched, whatever they are.
    /// </summary>
    [Theory]
    [InlineData("Provider=MSOLAP.8;Persist Security Info=True;Initial Catalog=sample-model-staging;Data Source=asazure://westus2.asazure.windows.net/sampleserver;MDX Compatibility=1;Safety Options=2;MDX Missing Member Mode=Error;Update Isolation Level=2")]
    [InlineData("Provider=MSOLAP.8;Persist Security Info=True;User ID=\"\";Initial Catalog=sample-model;Data Source=powerbi://api.powerbi.com/v1.0/11111111-1111-1111-1111-111111111111/sample-workspace;MDX Compatibility=1;Safety Options=2;MDX Missing Member Mode=Error;Update Isolation Level=2")]
    [InlineData("Provider=MSOLAP;Integrated Security=ClaimsToken;Identity Provider=https://login.microsoftonline.com/common, https://analysis.windows.net/powerbi/api, 22222222-2222-2222-2222-222222222222;Persist Security Info=True;Data Source=pbiazure://api.powerbi.com;Initial Catalog=33333333-3333-3333-3333-333333333333;MDX Compatibility= 1; MDX Missing Member Mode= Error; Safety Options= 2; Update Isolation Level= 2;Locale Identifier=1033;")]
    public void RoundTrips_StringsExcelAndPowerBiProduce(string connectionString)
    {
        var builder = new OlapConnectionStringBuilder(connectionString);
        var reread = new OlapConnectionStringBuilder(builder.ConnectionString);

        reread.DataSource.Should().Be(builder.DataSource);
        reread.InitialCatalog.Should().Be(builder.InitialCatalog);
        reread.Provider.Should().Be(builder.Provider);

        // Every setting carrying a value survives. An empty one - Excel writes `User ID=""` against
        // Power BI - does not, because DbConnectionStringBuilder drops empty values when it serialises.
        // Harmless: nothing re-parses its own output, and MSOLAP reads an empty user as no user.
        foreach (var key in builder.Keys.Cast<string>().Where(key => !string.IsNullOrEmpty(builder[key] as string)))
        {
            reread[key].Should().Be(builder[key], $"'{key}' carries a value");
        }
    }

    [Fact]
    public void BuildConnectionString_CapitalizesEveryWordOfEveryKey()
    {
        var builder = new OlapConnectionStringBuilder("provider=MSOLAP.8;INTEGRATED SECURITY=SSPI;Data Source=asazure://old/server;MDX Compatibility=1")
        {
            DataSource = "powerbi://new/workspace"
        };

        builder.BuildConnectionString().Should().Be(
            "Provider=MSOLAP.8;Integrated Security=SSPI;Data Source=powerbi://new/workspace;Mdx Compatibility=1"
        );
    }

    [Fact]
    public void BuildConnectionString_LeavesOutAnEmptyValue()
    {
        new OlapConnectionStringBuilder("Data Source=localhost;User ID=\"\"").BuildConnectionString().Should().Be("Data Source=localhost");
    }

    [Fact]
    public void DataSource_IsRequired()
    {
        var builder = new OlapConnectionStringBuilder("Provider=MSOLAP.8");

        builder.Invoking(x => x.DataSource).Should().Throw<Exception>().WithMessage("*Data Source*required*");
    }

    [Fact]
    public void RoundTrips_EveryTypedProperty()
    {
        var builder = new OlapConnectionStringBuilder
        {
            Provider = "MSOLAP",
            DataSource = "asazure://westus.asazure.windows.net/server-name",
            InitialCatalog = "Sales",
            Cube = "Model",
            IntegratedSecurity = "SSPI",
            EffectiveUserName = "user@example.com",
            UserId = "bob",
            Password = "secret"
        };

        var reread = new OlapConnectionStringBuilder(builder.ConnectionString);

        reread.Provider.Should().Be("MSOLAP");
        reread.DataSource.Should().Be("asazure://westus.asazure.windows.net/server-name");
        reread.InitialCatalog.Should().Be("Sales");
        reread.Cube.Should().Be("Model");
        reread.IntegratedSecurity.Should().Be("SSPI");
        reread.EffectiveUserName.Should().Be("user@example.com");
        reread.UserId.Should().Be("bob");
        reread.Password.Should().Be("secret");
    }
}
