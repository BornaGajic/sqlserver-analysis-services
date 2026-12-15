using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;

namespace SqlServerAnalysisServices.Model;

public record DaxQueryFilter
{
    private readonly string _tableColumn;

    public DaxQueryFilter(string tableColumn)
    {
        _tableColumn = tableColumn;
    }

    public static DaxQueryFilter Create(string tableColumn)
    {
        return new DaxQueryFilter(tableColumn);
    }

    public string Equals<T>(T value, string prefix = null, string suffix = null)
    {
        if (value is not null)
            return $"{prefix}{_tableColumn} = {NormalizeValue(value)}{suffix}";

        return string.Empty;
    }

    public string In<T>(IEnumerable<T> values, string prefix = null, string suffix = null)
    {
        if (values is not null)
        {
            var nonNullValues = values.Where(x => x is not null).ToList();

            if (nonNullValues.Count != 0)
            {
                var normalizedValues = nonNullValues.Select(x => NormalizeValue(x));
                return $"{prefix}{_tableColumn} IN {{ {string.Join(", ", normalizedValues)} }}{suffix}";
            }
        }

        return string.Empty;
    }

    public string Range<T>(T rangeStart, T rangeEnd, string prefix = null, string suffix = null)
    {
        string normalizedRangeStart = null;
        string normalizedRangeEnd = null;

        if (rangeStart is not null)
            normalizedRangeStart = NormalizeValue(rangeStart);

        if (rangeEnd is not null)
            normalizedRangeEnd = NormalizeValue(rangeEnd);

        if (normalizedRangeStart is not null || normalizedRangeEnd is not null)
        {
            var conditions = new List<string>();

            if (normalizedRangeStart is not null)
                conditions.Add($"{_tableColumn} >= {normalizedRangeStart}");

            if (normalizedRangeEnd is not null)
                conditions.Add($"{_tableColumn} <= {normalizedRangeEnd}");

            return $"{prefix}{string.Join(" && ", conditions)}{suffix}";
        }

        return string.Empty;
    }

    private static string NormalizeValue<T>(T value)
    {
        if (value == null)
            return string.Empty;

        if (value is DateTime dt)
            return $"DATE({dt.Year}, {dt.Month}, {dt.Day})";

        if (value is DateOnly date)
            return $"DATE({date.Year}, {date.Month}, {date.Day})";

        if (value is string text)
            return $"\"{text.Replace("\"", "\"\"")}\"";

        return value.ToString();
    }
}