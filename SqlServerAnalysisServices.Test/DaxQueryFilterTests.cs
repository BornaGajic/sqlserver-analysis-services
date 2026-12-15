using AwesomeAssertions;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Service;
using SqlServerAnalysisServices.Settings;
using Xunit;

namespace SqlServerAnalysisServices.Test;

public class DaxQueryFilterTests
{
    private static readonly DaxQueryFilter Filter = DaxQueryFilter.Create("'Sales'[Region]");

    [Fact]
    public void Equals_QuotesTextAndWrapsTheCondition() =>
        Filter.Equals("North", ", ", " ").Should().Be(", 'Sales'[Region] = \"North\" ");

    [Fact]
    public void Equals_DoublesAQuoteInsideText() =>
        Filter.Equals("North \"Coast\"").Should().Be("'Sales'[Region] = \"North \"\"Coast\"\"\"");

    [Fact]
    public void In_DoublesAQuoteInsideText() =>
        Filter.In(["say \"hi\""]).Should().Be("'Sales'[Region] IN { \"say \"\"hi\"\"\" }");

    [Fact]
    public void Equals_WritesADateTimeAsADaxDate() =>
        Filter.Equals(new DateTime(2026, 3, 9, 14, 30, 0)).Should().Be("'Sales'[Region] = DATE(2026, 3, 9)");

    [Fact]
    public void Equals_WritesADateOnlyAsADaxDate() =>
        Filter.Equals(new DateOnly(2026, 12, 31)).Should().Be("'Sales'[Region] = DATE(2026, 12, 31)");

    [Fact]
    public void Equals_LeavesANumberUnquoted() =>
        Filter.Equals(42).Should().Be("'Sales'[Region] = 42");

    public static TheoryData<string?[]?> NoValues => new() { null, Array.Empty<string?>(), new string?[] { null, null } };

    [Fact]
    public void Equals_DropsTheConditionWithoutAValue() =>
        Filter.Equals<string?>(null, ", ").Should().BeEmpty();

    [Fact]
    public void In_ListsTheValuesThatArePresent() =>
        Filter.In<string?>(["North", null, "South"], ", ").Should().Be(", 'Sales'[Region] IN { \"North\", \"South\" }");

    [Theory]
    [MemberData(nameof(NoValues))]
    public void In_DropsTheConditionWithoutAnyValue(string?[]? values) =>
        Filter.In(values!, ", ").Should().BeEmpty();

    [Fact]
    public void Range_BoundsBothEnds() =>
        Filter.Range(new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30), ", ")
            .Should().Be(", 'Sales'[Region] >= DATE(2026, 1, 1) && 'Sales'[Region] <= DATE(2026, 6, 30)");

    [Fact]
    public void Range_BoundsOnlyTheStartWhenTheEndIsMissing() =>
        Filter.Range<int?>(100, null).Should().Be("'Sales'[Region] >= 100");

    [Fact]
    public void Range_BoundsOnlyTheEndWhenTheStartIsMissing() =>
        Filter.Range<int?>(null, 200).Should().Be("'Sales'[Region] <= 200");

    [Fact]
    public void Range_DropsTheConditionWithoutEitherEnd() =>
        Filter.Range<int?>(null, null, ", ").Should().BeEmpty();
}
