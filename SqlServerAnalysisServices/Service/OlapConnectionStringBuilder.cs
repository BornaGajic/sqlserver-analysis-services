using System.Data.Common;
using System.Globalization;
using System.Text;
using SqlServerAnalysisServices.Model;

namespace SqlServerAnalysisServices.Service;

/// <summary>
/// A typed builder for MSOLAP connection strings, which the BCL has no equivalent of.
/// </summary>
/// <remarks>
/// It exists for the aliases. MSOLAP accepts several spellings of the same setting - <c>UID</c> and
/// <c>User ID</c>, <c>Catalog</c> and <c>Database</c> and <c>Initial Catalog</c> - where
/// <see cref="DbConnectionStringBuilder"/> sees unrelated keys, so hand-written access has to check
/// every form on read and clear the others on write, and a connection ends up carrying one setting
/// twice when it does not. Each key below is folded to one spelling, so the properties and the
/// inherited indexer agree however the connection string was written.
/// <para>
/// Deliberately only the settings this codebase reasons about. MSOLAP accepts dozens more -
/// <c>Packet Size</c>, <c>MDX Compatibility</c>, <c>Roles</c>, <c>Safety Options</c> - and they remain
/// reachable through the indexer; they are simply passed through as written rather than modelled here.
/// </para>
/// </remarks>
public sealed class OlapConnectionStringBuilder : DbConnectionStringBuilder
{
    private const string CubeKey = "Cube";
    private const string DataSourceKey = "Data Source";
    private const string EffectiveUserNameKey = "EffectiveUserName";
    private const string InitialCatalogKey = "Initial Catalog";
    private const string IntegratedSecurityKey = "Integrated Security";
    private const string PasswordKey = "Password";
    private const string ProviderKey = "Provider";
    private const string UserIdKey = "User ID";

    /// <summary>
    /// Alternative spellings MSOLAP accepts for the settings above, each mapped to the one stored.
    /// </summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Catalog"] = InitialCatalogKey,
        ["Database"] = InitialCatalogKey,
        ["PWD"] = PasswordKey,
        ["Server"] = DataSourceKey,
        ["Trusted_Connection"] = IntegratedSecurityKey,
        ["UID"] = UserIdKey
    };

    public OlapConnectionStringBuilder()
    {
    }

    /// <summary>
    /// Parses <paramref name="connectionString"/> and folds any alias it used onto the spelling this
    /// builder stores. Construct rather than assigning <see cref="DbConnectionStringBuilder.ConnectionString"/>,
    /// which is not virtual and so cannot fold.
    /// </summary>
    public OlapConnectionStringBuilder(string connectionString)
    {
        ConnectionString = connectionString;

        foreach (var alias in Aliases.Keys.Where(base.ContainsKey).ToList())
        {
            var canonical = Aliases[alias];

            if (!base.ContainsKey(canonical))
            {
                base[canonical] = base[alias];
            }

            base.Remove(alias);
        }
    }

    /// <summary>
    /// An object within the catalog, not the catalog itself: a cube in multidimensional, a perspective
    /// in tabular - where the model is exposed as a cube named <c>Model</c>.
    /// </summary>
    public string Cube
    {
        get => Read(CubeKey);
        set => Write(CubeKey, value);
    }

    /// <summary>The server, which every connection needs.</summary>
    /// <exception cref="Exception">The connection string names no data source.</exception>
    public string DataSource
    {
        get => Read(DataSourceKey) ?? throw new Exception($"'{DataSourceKey}' is a required connection string property.");
        set => Write(DataSourceKey, value);
    }

    /// <summary>
    /// The user the server evaluates security as, for a connection made by a service principal on
    /// someone's behalf.
    /// </summary>
    /// <remarks>
    /// This codebase already sets the identity per call rather than per connection, through
    /// <see cref="AnalysisServiceIdentity"/> on <c>DaxQuery.Settings</c> and <c>XmlaSoapRequest.Settings</c>. Prefer
    /// that unless the whole connection is for one user.
    /// </remarks>
    public string EffectiveUserName
    {
        get => Read(EffectiveUserNameKey);
        set => Write(EffectiveUserNameKey, value);
    }

    /// <summary>The database on the server. <see cref="Cube"/> selects within it.</summary>
    public string InitialCatalog
    {
        get => Read(InitialCatalogKey);
        set => Write(InitialCatalogKey, value);
    }

    public string IntegratedSecurity
    {
        get => Read(IntegratedSecurityKey);
        set => Write(IntegratedSecurityKey, value);
    }

    public string Password
    {
        get => Read(PasswordKey);
        set => Write(PasswordKey, value);
    }

    public string Provider
    {
        get => Read(ProviderKey);
        set => Write(ProviderKey, value);
    }

    public string UserId
    {
        get => Read(UserIdKey);
        set => Write(UserIdKey, value);
    }

    public override object this[string keyword]
    {
        get => base[Canonical(keyword)];
        set => base[Canonical(keyword)] = value;
    }

    /// <summary>
    /// The connection string with every word of every key capitalized. <see cref="DbConnectionStringBuilder.ConnectionString"/>
    /// lowercases them, which reads badly wherever a person sees the string; MSOLAP reads keys in any case.
    /// </summary>
    public string BuildConnectionString()
    {
        var connectionString = new StringBuilder();

        foreach (string key in Keys)
        {
            if (base[key] is string { Length: > 0 } value)
                AppendKeyValuePair(connectionString, CultureInfo.InvariantCulture.TextInfo.ToTitleCase(key), value);
        }

        return connectionString.ToString();
    }

    public override bool ContainsKey(string keyword) => base.ContainsKey(Canonical(keyword));

    public override bool Remove(string keyword) => base.Remove(Canonical(keyword));

    public override bool TryGetValue(string keyword, out object value) => base.TryGetValue(Canonical(keyword), out value);

    private static string Canonical(string keyword)
        => keyword is not null && Aliases.TryGetValue(keyword, out var canonical) ? canonical : keyword;

    private string Read(string key)
        => TryGetValue(key, out var value) && value is string { Length: > 0 } present ? present : null;

    /// <summary>A blank value removes the key rather than writing an empty one.</summary>
    private void Write(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            Remove(key);
            return;
        }

        this[key] = value;
    }
}