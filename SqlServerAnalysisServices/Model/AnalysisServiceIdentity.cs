namespace SqlServerAnalysisServices.Model;

/// <summary>
/// Who the model evaluates security as for a query a server or workspace administrator sends on someone's behalf: a user the
/// server resolves, or tabular model roles the caller names, whose filters can read <see cref="CustomData"/>.
/// </summary>
/// <remarks>
/// <para>
/// Both forms need the connecting identity to be a server or workspace administrator. An administrator that names no role reads
/// every row, so an identity in roles always names at least one.
/// </para>
/// <para>
/// A model role whose filter reads <c>CUSTOMDATA()</c> must have no members: anyone can set <c>CustomData</c> on their own
/// connection, and only an administrator can request a role it is not a member of.
/// </para>
/// <para>
/// Roles hold for the session from the moment it opens, so a DAX query in roles opens its own connection fixed to the query's
/// database rather than switching an open one.
/// </para>
/// </remarks>
public sealed record AnalysisServiceIdentity
{
    private AnalysisServiceIdentity()
    {
    }

    public string CustomData { get; private init; }
    public string EffectiveUserName { get; private init; }
    public IReadOnlyList<string> Roles { get; private init; } = [];

    /// <summary>Runs as <paramref name="userName"/>; null when there is no user, so the query runs as the connection's own identity.</summary>
    public static AnalysisServiceIdentity AsUser(string userName)
        => string.IsNullOrWhiteSpace(userName) ? null : new AnalysisServiceIdentity { EffectiveUserName = userName };

    /// <exception cref="ArgumentException"><paramref name="roles"/> names no role, or a blank one.</exception>
    public static AnalysisServiceIdentity InRoles(IEnumerable<string> roles, string customData)
    {
        var roleNames = roles?.ToList() ?? [];

        if (roleNames.Count == 0 || roleNames.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("An identity in roles names at least one role, and no blank one.", nameof(roles));

        return new AnalysisServiceIdentity { CustomData = customData, Roles = roleNames };
    }
}
