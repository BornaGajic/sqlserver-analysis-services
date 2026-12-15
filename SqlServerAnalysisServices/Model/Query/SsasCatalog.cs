using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SqlServerAnalysisServices.Common;
using SqlServerAnalysisServices.Extensions;
using SqlServerAnalysisServices.Model;
using SqlServerAnalysisServices.Settings;

namespace SqlServerAnalysisServices.Model
{
    /// <summary>
    /// The databases on the server. Server scoped, so one connection with no catalog selected lists all
    /// of them.
    /// </summary>
    /// <remarks>
    /// <c>DATE_MODIFIED</c> is the last change of any kind, not the last schema change specifically.
    /// </remarks>
    internal record SsasCatalog
    {
        public const string CatalogQuery = """
            SELECT
                [DATABASE_ID] AS [Id],
                [CATALOG_NAME] AS [Name],
                [DATE_MODIFIED] AS [Modified]
            FROM [$SYSTEM].[DBSCHEMA_CATALOGS]
        """;

        public string Id { get; init; }
        public string Name { get; init; }
        public DateTime Modified { get; init; }
    }

    /// <summary>
    /// The connected database's tabular model - its name, and when its structure last changed.
    /// </summary>
    /// <remarks>
    /// One row. <c>StructureModifiedTime</c> is the schema change specifically, where a catalog's
    /// <c>DATE_MODIFIED</c> moves for a data refresh too.
    /// </remarks>
    internal record SsasModel
    {
        public const string ModelQuery = """
            SELECT
                [Name],
                [StructureModifiedTime]
            FROM [$SYSTEM].[TMSCHEMA_MODEL]
        """;

        public string Name { get; init; }
        public DateTime? StructureModifiedTime { get; init; }
    }
}
