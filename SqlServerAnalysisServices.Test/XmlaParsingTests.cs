using AwesomeAssertions;
using Xunit;
using System.Xml;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Service;

namespace SqlServerAnalysisServices.Test;

public class XmlaParsingTests
{
    private const string XmlaNamespace = "urn:schemas-microsoft-com:xml-analysis";

    private static readonly string[] CallerProperties =
    [
        "<Properties><PropertyList><Catalog>Model</Catalog></PropertyList></Properties>",
        "<Properties />",
        "",
        "<Properties><PropertyList><EffectiveUserName>admin@example.com</EffectiveUserName><Roles>AllRows</Roles><CustomData>x</CustomData></PropertyList></Properties>"
    ];

    private static readonly Dictionary<string, (AnalysisServiceIdentity Identity, string[] Properties)> Identities = new()
    {
        ["user"] = (AnalysisServiceIdentity.AsUser("user@example.com"), ["EffectiveUserName=user@example.com"]),
        ["roles"] = (
            AnalysisServiceIdentity.InRoles(["SalesReader", "RegionReader"], "user@example.com"),
            ["Roles=SalesReader,RegionReader", "CustomData=user@example.com"]
        ),
        ["roles without custom data"] = (AnalysisServiceIdentity.InRoles(["SalesReader"], null), ["Roles=SalesReader"])
    };

    public static TheoryData<string, string> CallerPropertiesByIdentity
    {
        get
        {
            var cases = new TheoryData<string, string>();

            foreach (var properties in CallerProperties)
            {
                foreach (var identity in Identities.Keys)
                    cases.Add(properties, identity);
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(CallerPropertiesByIdentity))]
    public void ApplyIdentity_RunsEveryRequestAsItsIdentityAlone(string properties, string identityName)
    {
        var (identity, expectedProperties) = Identities[identityName];
        var request = $"""
            <Envelope xmlns="http://schemas.xmlsoap.org/soap/envelope/">
              <Body>
                <Execute xmlns="{XmlaNamespace}">
                  <Command><Statement>EVALUATE Sales</Statement></Command>
                  {properties}
                </Execute>
              </Body>
            </Envelope>
            """;

        var document = new XmlDocument();
        document.LoadXml(XmlaParsing.ApplyIdentity(request, identity));

        var identityProperties = document.GetElementsByTagName("PropertyList", XmlaNamespace)
            .OfType<XmlElement>()
            .SelectMany(list => list.ChildNodes.OfType<XmlElement>())
            .Where(property => property.LocalName is "EffectiveUserName" or "Roles" or "CustomData")
            .Select(property => $"{property.LocalName}={property.InnerText}");

        identityProperties.Should().Equal(expectedProperties);
    }

    [Fact]
    public void ApplyIdentity_KeepsTheOtherProperties()
    {
        var request = $"""
            <Execute xmlns="{XmlaNamespace}">
              <Properties><PropertyList><Catalog>Model</Catalog><EffectiveUserName>admin@example.com</EffectiveUserName></PropertyList></Properties>
            </Execute>
            """;

        var document = new XmlDocument();
        document.LoadXml(XmlaParsing.ApplyIdentity(request, AnalysisServiceIdentity.InRoles(["SalesReader"], "user@example.com")));

        document.GetElementsByTagName("Catalog", XmlaNamespace).OfType<XmlElement>().Single().InnerText.Should().Be("Model");
    }

    [Fact]
    public void ApplyIdentity_RejectsARequestWithoutAnXmlaMethod()
    {
        var applying = () => XmlaParsing.ApplyIdentity("<Execute><Properties /></Execute>", AnalysisServiceIdentity.AsUser("user@example.com"));

        applying.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void UnaliasFabricColumnNames_RewritesSchemaAndRowsWithXmlSafeNames()
    {
        const string response = """
        <root xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:sql="urn:schemas-microsoft-com:xml-sql">
          <xsd:schema>
            <xsd:element name="C00" sql:field="Display Name" type="xsd:string" />
            <xsd:element name="CATALOG_NAME" sql:field="CATALOG_NAME" type="xsd:string" />
          </xsd:schema>
          <row>
            <C00>Revenue</C00>
            <CATALOG_NAME>Model</CATALOG_NAME>
          </row>
        </root>
        """;

        var result = XmlaParsing.UnaliasFabricColumnNames(response);

        result.Should().Contain("name=\"Display_x0020_Name\"");
        result.Should().Contain("<Display_x0020_Name>Revenue</Display_x0020_Name>");
        result.Should().NotContain("name=\"C00\"");
        result.Should().NotContain("<C00>Revenue</C00>");
    }

    [Theory]
    [InlineData("")]
    [InlineData("<root><xsd:element name=\"CATALOG_NAME\" sql:field=\"CATALOG_NAME\" /></root>")]
    [InlineData("<root xmlns:xsd=\"x\" xmlns:sql=\"s\"><xsd:element name=\"C00\" sql:field=\"\" /><row><C00>1</C00></row></root>")]
    [InlineData("<root xmlns:xsd=\"x\" xmlns:sql=\"s\"><xsd:element name=\"C00\" sql:field=\"C00\" /><row><C00>1</C00></row></root>")]
    public void UnaliasFabricColumnNames_LeavesAResponseWithoutARealAliasUntouched(string response) =>
        XmlaParsing.UnaliasFabricColumnNames(response).Should().Be(response);

    [Fact]
    public void UnaliasFabricColumnNames_KeepsTheAttributesOfARenamedCell()
    {
        const string response = """
        <root xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:sql="urn:schemas-microsoft-com:xml-sql" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
          <xsd:element name="C00" sql:field="Amount" type="xsd:decimal" />
          <row><C00 xsi:nil="true" /></row>
        </root>
        """;

        var document = new XmlDocument();
        document.LoadXml(XmlaParsing.UnaliasFabricColumnNames(response));

        var cell = document.GetElementsByTagName("row").OfType<XmlElement>().Single().ChildNodes.OfType<XmlElement>().Single();
        cell.LocalName.Should().Be("Amount");
        cell.GetAttribute("nil", "http://www.w3.org/2001/XMLSchema-instance").Should().Be("true");
    }

    [Theory]
    [InlineData("<Statement>DRILLTHROUGH SELECT</Statement><Content>Data</Content>", "<Statement>DRILLTHROUGH SELECT</Statement><Content>SchemaData</Content>")]
    [InlineData("<Statement>EVALUATE Sales</Statement><Content>Data</Content>", "<Statement>EVALUATE Sales</Statement><Content>Data</Content>")]
    public void ProcessDrillthroughRequest_AsksForTheSchemaOnlyOnADrillthrough(string request, string expected) =>
        XmlaParsing.ProcessDrillthroughRequest(request).Should().Be(expected);

    [Fact]
    public void ProcessDrillthroughResponse_GivesEveryRowEveryColumnInSchemaOrder()
    {
        const string response = """
        <root xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:sql="urn:schemas-microsoft-com:xml-sql">
          <xsd:element name="Order_x0020_Id" sql:field="Order Id" />
          <xsd:element name="Amount" sql:field="Amount" />
          <xsd:element name="Memo" sql:field="Memo" />
          <row><Amount>10</Amount><Order_x0020_Id>1001</Order_x0020_Id></row>
          <row><Memo>note</Memo></row>
        </root>
        """;

        var document = new XmlDocument();
        document.LoadXml(XmlaParsing.ProcessDrillthroughResponse(response));

        var rows = document.GetElementsByTagName("row")
            .OfType<XmlElement>()
            .Select(row => string.Join("|", row.ChildNodes.OfType<XmlElement>().Select(cell => $"{cell.LocalName}={cell.InnerText}")))
            .ToList();

        rows.Should().Equal("Order_x0020_Id=1001|Amount=10|Memo=", "Order_x0020_Id=|Amount=|Memo=note");
    }

    [Theory]
    [InlineData("<xsd:element name=\"Amount\" sql:field=\"Amount\" />")]
    [InlineData("<xsd:element name=\"Amount\" sql:field=\"Amount\" /><row><Amount>10</Amount></row>")]
    [InlineData("<row><Amount>10</Amount></row>")]
    public void ProcessDrillthroughResponse_LeavesACompleteOrEmptyResponseUntouched(string body)
    {
        var response = $"""<root xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:sql="urn:schemas-microsoft-com:xml-sql">{body}</root>""";

        XmlaParsing.ProcessDrillthroughResponse(response).Should().Be(response);
    }
}
