using System.Text.Json;
using AwesomeAssertions;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Service;
using SqlServerAnalysisServices.Settings;
using Xunit;

namespace SqlServerAnalysisServices.Test;

public class SsasProcessScriptBuilderTests
{
    [Fact]
    public void Build_ListsEachObjectWithOnlyTheLevelsItNames()
    {
        var script = new SsasProcessScriptBuilder()
            .CreateObject(target => target.Database("Model").Table("Sales").Partition("2026"))
            .CreateObject(target => target.Database("Model").Table("Customer").Partition(" "))
            .CreateObject(target => target.Database("Model").Table(""))
            .Build();

        var objects = JsonDocument.Parse(script).RootElement.GetProperty("refresh").GetProperty("objects");

        objects.EnumerateArray()
            .Select(target => string.Join(",", target.EnumerateObject().Select(property => $"{property.Name}={property.Value.GetString()}")))
            .Should().Equal("database=Model,partition=2026,table=Sales", "database=Model,table=Customer", "database=Model");
    }

    [Fact]
    public void CreateFullRefreshScript_RefreshesTheWholeDatabase()
    {
        var builder = SsasProcessScriptBuilder.CreateFullRefreshScript("Model");

        var refresh = JsonDocument.Parse(builder.Build()).RootElement.GetProperty("refresh");

        refresh.GetProperty("type").GetString().Should().Be("full");
        refresh.GetProperty("objects").EnumerateArray().Single().EnumerateObject().Select(property => property.Name).Should().Equal("database");
        builder.ProcessingObjects.Single().Should().BeEquivalentTo(new { DatabaseName = "Model", TableName = (string?)null, PartitionName = (string?)null });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Database_TreatsABlankNameAsNoDatabase(string databaseName) =>
        new SsasProcessObject().Database(databaseName).DatabaseName.Should().BeNull();
}
