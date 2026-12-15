namespace SqlServerAnalysisServices.Model;

public record SsasServer
{
    public string Name { get; init; }
    public string FullName { get; init; }
    public string Tier { get; init; }

    /// <summary>The SKU alone, in the form <c>ScaleAsync</c> takes; <see cref="Tier"/> is the label around it.</summary>
    public string Sku { get; init; }
    public string Location { get; init; }

    /// <summary>One of <see cref="AnalysisServerState"/>.</summary>
    public string State { get; init; }
    public DateTime Created { get; init; }
    public string CreatedBy { get; init; }
    public DateTime LastModified { get; init; }
    public string LastModifiedBy { get; init; }
    public IEnumerable<string> Administrators { get; init; }
    public bool IsOnline => string.Equals(State, AnalysisServerState.Active, StringComparison.OrdinalIgnoreCase);
}