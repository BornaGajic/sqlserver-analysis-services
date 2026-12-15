# SqlServerAnalysisServices

A .NET 10 library for working with tabular Analysis Services models through one interface, whichever product hosts them:

- **SQL Server Analysis Services** - an instance you run yourself
- **Azure Analysis Services** (AAS)
- **Microsoft Fabric / Power BI Premium** XMLA endpoints, backed by a Fabric capacity

It wraps [ADOMD.NET](https://learn.microsoft.com/en-us/analysis-services/client-libraries) for DAX and
[AMO/TOM](https://learn.microsoft.com/en-us/analysis-services/tom/introduction-to-the-tabular-object-model-tom-in-analysis-services-amo)
for models, and adds:

- DAX queries mapped to your own types
- TMSL processing (refresh) scripts
- model role management
- database introspection (tables, partitions, data sources)
- XMLA pass-through
- start, pause and scale for servers that have a resource to manage
- querying as another user or as model roles
- one automatic retry for failures that another attempt can fix

## Getting started

Configure the `AnalysisService` section and register the library:

```json
{
  "AnalysisService": {
    "Provider": "Fabric",
    "ConnectionString": "Provider=MSOLAP.8;Data Source=powerbi://api.powerbi.com/v1.0/myorg/MyWorkspace;Initial Catalog=MyModel",
    "Azure": {
      "TenantId": "...",
      "ClientId": "...",
      "ClientSecret": "...",
      "SubscriptionId": "...",
      "ResourceGroupName": "...",
      "ResourceName": "my-capacity"
    }
  }
}
```

```csharp
services.RegisterAnalysisServices(configuration);
```

`IAnalysisService` is then available for injection as a singleton:

```csharp
public class SalesReport(IAnalysisService analysis)
{
    public IEnumerable<RegionRow> Regions() => analysis.Query<RegionRow>("""
        EVALUATE SELECTCOLUMNS('Region', "RegionId", Region[Region Id], "RegionName", Region[Region Name])
        """);
}
```

The library logs through `ILogger`; `RegisterAnalysisServices` calls `AddLogging()`, which is harmless if your host already did.

### A second server

Describe it with settings of your own and register it under a key:

```csharp
services.RegisterAnalysisServices(configuration);   // the configured one, and the factory the keyed one is built by
services.RegisterAnalysisServices("etl", new AnalysisServerSettings
{
    Provider = AnalysisServerType.AzureAnalysisServices,
    ConnectionString = "Provider=MSOLAP.8;Data Source=asazure://westus.asazure.windows.net/etlserver",
    Azure = new AzureResource { /* ... */ }
});

public class Etl([FromKeyedServices("etl")] IAnalysisService analysis) { }
```

Prefer the keyed registration over calling `IAnalysisServiceFactory.Create(settings)` yourself: the registration is a singleton, so the connection, its server manager and their caches are built once.

## Providers

`Provider` names the product at the other end. It defaults to `SqlServerAnalysisServices`, so a configuration that says nothing gets no Azure behaviour by accident. The factory cross-checks it against the connection string and refuses to build when they disagree (an `asazure://` data source with the default provider, for example).

| | SqlServerAnalysisServices | AzureAnalysisServices | Fabric |
|---|---|---|---|
| Data source | instance name or host | `asazure://` (or `link://` alias) | `powerbi://` (or `pbiazure://`) |
| Service | `ClassicAnalysisService` | `ClassicAnalysisService` | `FabricAnalysisService` |
| Server manager | `UnmanagedAnalysisServerManager` | `AnalysisServerManager` | `FabricCapacityManager` |
| Azure resource behind it | none | `Microsoft.AnalysisServices/servers` | `Microsoft.Fabric/capacities` |
| What is running | `DISCOVER_LOCKS` / `DISCOVER_SESSIONS` | same | Power BI Admin "Get Refreshables" |
| Cancel a refresh | `CancelSession` by SPID | same | not supported - cancel the call's own token |
| XMLA transport | SDK | HTTPS with a bearer token | SDK |

`IAnalysisService.Server` is the `IAnalysisServerManager` for the server behind the connection:

```csharp
if (analysis.Server is { IsManageable: true } server && !server.IsActive())
{
    await server.StartAsync(onStarted: () => Notify("Resuming"));
}
```

`IsManageable` says whether there is a resource that can be read and controlled. An instance you run yourself never has one: its manager still answers reads (`IsActive`, `GetServerAsync`) by connecting, but start, pause and scale throw `NotSupportedException`. The service-level `StartServer`, `PauseServer` and `ScaleAsync` check `IsManageable` first and return `false` instead.

### Credentials

`AnalysisServerSettings.Azure` is an `AzureResource`: the resource coordinates plus the identity that reaches it.

| Field | Used for |
|---|---|
| `SubscriptionId`, `ResourceGroupName`, `ResourceName` | locating the Azure resource (AAS takes its name from the data source, so `ResourceName` is not needed there) |
| `TenantId`, `ClientId`, `ClientSecret` | a service principal |
| `ManagedIdentityClientId` | a managed identity |
| `Username`, `Password` | an instance you run yourself, written onto the connection |

Token credentials are chained: service principal, then managed identity, then `DefaultAzureCredential` (environment variables, Azure CLI, and so on).

| | SqlServerAnalysisServices | AzureAnalysisServices | Fabric |
|---|---|---|---|
| Token scope | none | AAS, per region | Power BI |
| Integrated security | yes, through the connection string | no | no |
| Username and password | yes, in the connection string or on `Azure` | no | no |
| Service principal / managed identity | no | yes | yes |
| Ambient identity | n/a | yes | connects, but the capacity is not manageable |
| Manageable needs | n/a | subscription and resource group | the three coordinates **and** a service principal or managed identity |

A password given in the connection string is moved off it and onto the credential, so it is not carried around in the string.

## Querying

```csharp
// Mapped to a type
var rows = analysis.Query<RegionRow>("EVALUATE 'Region'");

// With parameters, a target database, and a timeout
var sales = analysis.Query<SalesRow>(new DaxQuery
{
    Query = "EVALUATE FILTER('Sales', 'Sales'[Region] = @Region)",
    Param = new { Region = "West" },
    Settings = new DaxQuerySettings { Database = "SalesModel", Timeout = 120 }
});

// One value
var total = analysis.Scalar<decimal>(new DaxQuery { Query = "EVALUATE ROW(\"Total\", SUM('Sales'[Amount]))" });
```

`DaxQueryFilter` builds optional filter fragments (`Equals`, `In`, `Range`) that drop out when the value is null.

Attributes on your result types:

| Attribute | Purpose |
|---|---|
| `[DaxColumnName("Column")]` | maps a property to a DAX column with a different name |
| `[DaxNotMapped]` | leaves the property out of result mapping |
| `[SkipDaxQueryParameter]` | leaves the property out of parameter generation; `Condition = SkipIfNull` skips it only when null |

### Retry

`Query` and `Scalar` run a failed query once more, after a short delay and on a new connection, when `AnalysisTransientFaultHandling.IsTransient` says another attempt can fix it. That covers, for example, a Fabric model that moved to another node after its capacity was scaled. Authentication and configuration failures are never retried, and neither are processing, XMLA requests or catalog reads. The decision reads server error codes and connection causes, never message text.

## Querying as someone else

A query sent on someone's behalf carries an `AnalysisServiceIdentity` in its settings. Without one it runs as the connection's own identity, which for a server or workspace administrator means every row.

```csharp
// As a user the server resolves
var asUser = new DaxQuerySettings { Identity = AnalysisServiceIdentity.AsUser("jane@contoso.com") };

// As tabular model roles, with custom data for filters that read CUSTOMDATA()
var inRoles = new DaxQuerySettings
{
    Identity = AnalysisServiceIdentity.InRoles(["RegionReader"], customData: "jane@contoso.com")
};
```

- **A user:** DAX switches the open connection to them (`EffectiveUserName`); XMLA adds `EffectiveUserName` to every property list. The server has to be able to resolve the user.
- **Roles:** these are the *model roles* defined in the semantic model, not anything in your application. DAX opens a connection whose string carries `Roles`, `CustomData` and the query's database, because roles hold from the moment a session opens. XMLA adds `Roles` and `CustomData` to every property list. `InRoles` refuses an empty list.
- Both need the connecting identity to be a server or workspace administrator. An administrator who names no role would read every row, which is why the list may not be empty.
- A model role whose filter reads `CUSTOMDATA()` must have **no members**: anyone can set `CustomData` on their own connection, and only an administrator can request a role they are not a member of.

Deciding which identity a given user gets (for example mapping your application's roles to model roles) is up to the caller.

## XMLA

```csharp
string response = await analysis.SendXmlaRequestAsync(new XmlaSoapRequest
{
    Request = xml,
    Settings = new XmlaSoapSettings { Identity = AnalysisServiceIdentity.AsUser(upn) }
});
```

XMLA requests often come from a browser, so when an identity is supplied `XmlaParsing.ApplyIdentity` first removes any `EffectiveUserName`, `Roles` or `CustomData` the request brought itself, then adds the real ones to the property list of **every** Execute and Discover (creating the list when it is missing). A request with no Execute or Discover is refused. Without that, a caller could run as the server's own identity or as someone else.

`XmlaParsing` also has helpers for drillthrough requests and for Fabric's aliased column names.

## Processing

```csharp
analysis.Process(builder => builder
    .CreateObject(o => o.Database("MyDb").Table("Sales"))
    .CreateObject(o => o.Database("MyDb").Table("Ledger").Partition("2026")));

analysis.Process(SsasProcessScriptBuilder.CreateFullRefreshScript("MyDb"));   // a whole database
analysis.Process(tmslJson);                                                    // or your own TMSL
```

The builder produces a TMSL `refresh` script; the refresh type is always `full`. Pass a `CancellationToken` to cancel a running command.

`IsProcessing(databaseName)` and `GetSsasLocks()` report what is running. `CancelProcessing(databaseName)` cancels refreshes by session on SSAS and AAS; on Fabric it throws `NotSupportedException`, so cancel the token you passed to `Process` instead.

`PauseServer` and `ScaleAsync` refuse (`Exception`: "A database is currently being processed.") while something is refreshing.

## Scaling and lifecycle

```csharp
await analysis.ScaleAsync("F64");
await analysis.ScaleAsync("F64", withShutdown: true);
await analysis.PauseServerAsync();
await analysis.StartServerAsync();
```

- A blank or unsupported tier returns `false` rather than throwing, so a caller that scales on a schedule can leave the tier empty to say "do not scale". Fabric tiers must be F-series (`IsSkuSupported`).
- `withShutdown` pauses the Fabric capacity, applies the SKU change and resumes it, awaiting each step; a capacity that was not running is left that way, and it resumes even if the caller cancels mid-way. It has no effect on AAS, which scales in place.
- Fabric: a capacity that is paused is resumed automatically before a connection is opened against it (`EnsureAvailable`). AAS and local instances are never started by a read.
- An identity without rights on the capacity gets an `AnalysisServerNotAllowedException` with a readable message instead of Azure's raw authorization error.

## Roles and structure

```csharp
var roles = analysis.ManageDatabaseRoles("MyDb");
roles.CreateRole("Readers", "Report readers", SsasRolePermission.Read);
roles.AddExternalMembers("Readers", "jane@contoso.com");
var members = roles.GetRoleExternalMembers("Readers");

var structure = analysis.DatabaseStructure("MyDb");
var tables = structure.Description;          // tables, partitions, data sources, row counts, sizes
var properties = structure.Properties();     // size, last processed, last schema update
```

Role and structure reads are cached per server. Role changes refuse to run while the database is being processed.

Other reads: `GetDatabases()`, `GetSchemaUpdateTimes()` (last model-structure change per database), `GetServerDetailsAsync()` (an `SsasServer` whose `State` is one of `AnalysisServerState`; AAS's "Succeeded" is reported as `Active`) and `TestConnection()`.

## Layout

```
SqlServerAnalysisServices/
  Attribute/    DAX mapping attributes
  Common/       IAnalysisService, IAnalysisServerManager, IAnalysisServiceFactory, ISsasRoleManager, ISsasDatabaseStructure
  Extensions/   ADOMD command execution, TOM/XMLA transport, XmlaParsing, Azure token helpers
  Model/        Models, DaxQuery, AnalysisServiceIdentity, AzureResource, SsasServer, ...
  Service/      AnalysisService (abstract base) and AnalysisEngine (what no provider repeats),
                SsasConnection, OlapConnectionStringBuilder, AnalysisTransientFaultHandling,
                SsasRoleManager, SsasDatabaseStructure, SsasProcessScriptBuilder
    Classic/    ClassicAnalysisService, AnalysisServerManager, UnmanagedAnalysisServerManager
    Fabric/     FabricAnalysisService, FabricCapacityManager
  Settings/     AnalysisServerSettings, AnalysisServerType
  Startup/      RegisterAnalysisServices
SqlServerAnalysisServices.Test/
```

`ClassicAnalysisService` and `FabricAnalysisService` both derive from `AnalysisService`, which forwards everything that does not depend on the endpoint to `AnalysisEngine`. Each concrete service supplies only `GetSsasLocks`, `CancelProcessing` and the XMLA transport.

## Tests

```
dotnet test SqlServerAnalysisServices.Test
```

The unit tests need no server: Azure calls are replaced through overridable hooks and ADOMD exceptions are built by reflection. `SsasTest.T01` talks to a real instance and runs only in a debugger; point `AnalysisService:ConnectionString` in `appsettings.json` (or user secrets) at one to use it.
