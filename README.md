# EntityFramework.DataMigrations

Apply versioned **data changes** with an Entity Framework `DbContext`. Write each
change as a C# class, give it a stable ID, and run the pending changes in order.
The library records applied IDs in `__DataMigrationHistory`.

**Using a coding agent?** The
[`data-migrations` skill](https://github.com/schwarzr/skills/blob/main/skills/data-migrations/SKILL.md)
guides agents through EF Core and EF6 setup, choosing stable migration IDs,
and checking which changes will run before deployment.

For example, adding a nullable `CurrencyId` column to `Orders` is a **schema
migration**. Inserting a USD currency and assigning it to old orders that have
no currency are **data migrations**. Your schema deployment creates the tables
and columns; this library runs the code that changes their contents.

Use it for reference data, backfills, or one-time corrections. To change data
again after deployment, add a new migration rather than editing one that has
already run.

[EF Core quickstart](#ef-core-quickstart) |
[Existing EF Core applications](#integrate-with-an-existing-ef-core-application) |
[EF6](#entity-framework-6) |
[Migration IDs and history](#discovery-ordering-and-history) |
[Separate assemblies](#migrations-in-a-separate-assembly) |
[Transactions](#transactions-and-deployment)

## Choose a package

| Data access library | NuGet package | Library targets on this branch |
| --- | --- | --- |
| EF Core 11 | [Extensions.EntityFrameworkCore.DataMigration](https://www.nuget.org/packages/Extensions.EntityFrameworkCore.DataMigration) | `net11.0` |
| Entity Framework 6 | [Extensions.EntityFramework.DataMigration](https://www.nuget.org/packages/Extensions.EntityFramework.DataMigration) | `net472`, `netstandard2.1` |

Use the package for your `DbContext` type. The two implementations have
similar APIs but different namespaces and setup. This guide describes the
code on this branch. Published versions can differ in migration ordering,
validation, change tracking and cancellation. Check the
[upgrade guidance](#discovery-ordering-and-history) and the
[EF6 rerun warning](#entity-framework-6) before deploying an older package.

For EF Core, match the package's major version to your EF Core provider.
For example, an EF Core 10 application can install the published 10.x package:

```powershell
dotnet add package Extensions.EntityFrameworkCore.DataMigration --version 10.0.0
```

For EF Core 11, use the 11.x package once published or follow the quickstart
below to reference the library directly from this checkout.

## EF Core quickstart

This example uses a new SQL Server LocalDB database on Windows. It creates one
order without a currency, applies two migrations, and prints the result. You
can run it twice to see what happens when there is nothing left to apply.

### 1. Create a console application

With the .NET 11 SDK and SQL Server LocalDB installed, run these commands
from the repository root. They create `ShopDemo` **beside** the checkout.

```powershell
dotnet new console -f net11.0 -o ..\ShopDemo
dotnet add ..\ShopDemo\ShopDemo.csproj reference .\src\Extensions.EntityFrameworkCore.DataMigration\Extensions.EntityFrameworkCore.DataMigration.csproj
Set-Location ..\ShopDemo
dotnet add package Microsoft.EntityFrameworkCore.SqlServer --version 11.0.1
sqllocaldb start MSSQLLocalDB
```

In an application that already references the matching NuGet package, omit
the project reference. The SQL Server provider is a separate dependency.

### 2. Configure the context and define the migrations

Replace `Program.cs` with the following code. Use a fresh database name if
`DataMigrationsShopDemo` already exists. The example assumes that all orders
without a currency were originally priced in USD.

```csharp
using Extensions.EntityFrameworkCore.DataMigration;
using Microsoft.EntityFrameworkCore;

var options = new DbContextOptionsBuilder<ShopContext>()
    .UseSqlServer(@"Server=(localdb)\MSSQLLocalDB;Database=DataMigrationsShopDemo;Integrated Security=true")
    .UseDataMigrations()
    .Options;

await using var db = new ShopContext(options);

// Only for this fresh demo database. Existing applications should deploy their schema.
if (await db.Database.EnsureCreatedAsync())
{
    db.Orders.Add(new Order());
    await db.SaveChangesAsync();
}

var migrator = db.DataMigrator();
var pending = await migrator.GetPendingMigrationsAsync();
Console.WriteLine($"Pending: {string.Join(", ", pending)}");

var executed = await migrator.MigrateAsync();
Console.WriteLine($"Executed: {executed.Count()}");

var applied = await migrator.GetAppliedMigrationsAsync();
Console.WriteLine($"Applied: {string.Join(", ", applied)}");

var order = await db.Orders.AsNoTracking().SingleAsync();
Console.WriteLine($"Order currency: {order.CurrencyId}");

public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Currency> Currencies => Set<Currency>();
}

public sealed class Order
{
    public int Id { get; set; }
    public string? CurrencyId { get; set; }
    public Currency? Currency { get; set; }
}

public sealed class Currency
{
    public required string Id { get; set; }
    public required string Name { get; set; }
}

// Without an attribute, the class name is the migration ID.
public sealed class D0001_AddUsd : IDataMigration<ShopContext>
{
    public async Task ApplyAsync(ShopContext db, CancellationToken cancellationToken)
    {
        if (!await db.Currencies.AnyAsync(c => c.Id == "USD", cancellationToken))
        {
            db.Currencies.Add(new Currency { Id = "USD", Name = "US dollar" });
        }
    }
}

// An explicit ID keeps the history entry independent of the class name.
[MigrationId("D0002_BackfillOrderCurrency")]
public sealed class BackfillOrderCurrency : IDataMigration<ShopContext>
{
    public async Task ApplyAsync(ShopContext db, CancellationToken cancellationToken)
    {
        await db.Orders
            .Where(o => o.CurrencyId == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(o => o.CurrencyId, "USD"),
                cancellationToken);
    }
}
```

The first migration adds a tracked entity. The migrator calls `SaveChangesAsync`
after each `ApplyAsync`, so the currency is available to the second migration.
The second uses a relational EF Core bulk update: it changes only orders with a
missing currency, without loading every order into memory.

### 3. Run it twice

```powershell
dotnet run
dotnet run
```

On the first run:

```text
Pending: D0001_AddUsd, D0002_BackfillOrderCurrency
Executed: 2
Applied: D0001_AddUsd, D0002_BackfillOrderCurrency
Order currency: USD
```

On the second run, `Pending` is empty and `Executed` is `0`. The applied IDs
and the order's currency stay the same. The database remains in LocalDB so
you can inspect it.

## Integrate with an existing EF Core application

### Register the context

Call `UseDataMigrations()` **after** configuring the database provider. The
extension methods live in `Microsoft.EntityFrameworkCore`; migration types
and options live in `Extensions.EntityFrameworkCore.DataMigration`.

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

builder.Services.AddDbContext<ShopContext>(options =>
    options.UseSqlServer(connectionString)
           .UseDataMigrations());
```

Registration adds `DataMigrationHistoryRow` to the EF Core model. It does
**not** create the table in an existing database or execute any data changes.
Use the same options at design time, including in an
`IDesignTimeDbContextFactory<ShopContext>` if you have one.

`UseDataMigrations()` captures the migration assembly name when you configure
the options. If you customize EF Core's `IModelCustomizer`, register it by
implementation type so the library can wrap it and preserve your model
configuration. Factory and instance registrations are not supported.

### Deploy the schema before the data

If you use EF Core schema migrations, scaffold a migration after enabling
`UseDataMigrations()` and check that it creates `__DataMigrationHistory`.
For example, in the project configured for the EF Core CLI:

```powershell
dotnet ef migrations add AddDataMigrationHistory --context ShopContext
dotnet ef database update --context ShopContext
```

If your deployment process applies schema migrations instead, run the data
migrator after that step. The following method shows both operations together
for a deployment runner that owns schema updates. Omit the first call if the
schema has already been deployed.

```csharp
static async Task UpgradeShopAsync(IServiceProvider services, CancellationToken token)
{
    await using var scope = services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ShopContext>();

    await db.Database.MigrateAsync(token);       // EF Core schema migrations
    await db.DataMigrator().MigrateAsync(token); // This library's data migrations
}
```

Do not mix the quickstart's `EnsureCreatedAsync()` with EF Core schema
migrations on the same database. For a backfill that precedes a `NOT NULL`
constraint, deploy the nullable column first, run the data migration, then
enforce the constraint in a later schema deployment.

## Entity Framework 6

EF6 uses `System.Data.Entity.DbContext` and a separate `DataMigrationContext`
for history. There is no `UseDataMigrations()` registration. Construct a
`DataMigrator` with your application context and `DataMigrationOptions`.

This branch raises the minimum .NET Framework version from 4.6.2 to 4.7.2.
Retarget older .NET Framework applications before upgrading. The
`netstandard2.1` target is unchanged.

In an SDK-style .NET Framework 4.7.2 console project, install the EF6 packages:

```powershell
dotnet add package EntityFramework --version 6.5.1
dotnet add package Extensions.EntityFramework.DataMigration --version 6.5.0
```

Replace `Program.cs` with the following code and run it with `dotnet run`.
This example uses a different SQL Server LocalDB database from the EF Core demo.
`CreateIfNotExists()` is for the demo only; use your normal schema deployment
for an existing application.

```csharp
using System;
using System.Data.Entity;
using System.Threading;
using System.Threading.Tasks;
using Extensions.EntityFramework.DataMigration;

public static class Program
{
    public static async Task Main()
    {
        const string connectionString =
            @"Server=(localdb)\MSSQLLocalDB;Database=DataMigrationsLegacyDemo;Integrated Security=true";

        using (var db = new LegacyShopContext(connectionString))
        {
            db.Database.CreateIfNotExists();
            var migrator = new DataMigrator(db, new DataMigrationOptions());
            var executed = await migrator.MigrateAsync();
            Console.WriteLine("Executed: " + string.Join(", ", executed));
        }
    }
}

public class LegacyShopContext : DbContext
{
    public LegacyShopContext(string connectionString) : base(connectionString) { }
    public DbSet<Currency> Currencies { get; set; }
}

public class Currency
{
    public string Id { get; set; }
    public string Name { get; set; }
}

[MigrationId("D0001_AddUsd")]
public class AddUsd : IDataMigration<LegacyShopContext>
{
    public async Task ApplyAsync(LegacyShopContext db, CancellationToken cancellationToken)
    {
        if (!await db.Currencies.AnyAsync(c => c.Id == "USD", cancellationToken))
        {
            db.Currencies.Add(new Currency { Id = "USD", Name = "US dollar" });
        }
    }
}
```

The history context uses the application's database connection and joins its
current transaction. If you manage the schema yourself and the table does not
yet exist, you can provision it before running EF6 with a restricted database
account. For SQL Server with the default schema:

```sql
CREATE TABLE dbo.__DataMigrationHistory (
    MigrationId nvarchar(150) NOT NULL PRIMARY KEY
);
```

> [!WARNING]
> The published EF6 package `6.5.0` used above can report `D0002` as pending
> even when both `D0001` and `D0002` are recorded. This is fixed in the
> [EF6 source on this branch](src/Extensions.EntityFramework.DataMigration/DataMigrator.cs).
> Before rerunning `6.5.0`, compare `GetPendingMigrationsAsync()` with
> `GetAppliedMigrationsAsync()`. If any ID appears in both, stop rather
> than replaying it.

## Discovery, ordering, and history

By default, `DataMigrator` scans the assembly containing the **runtime type**
of the context. It finds compatible `IDataMigration<TContext>` implementations.
For example, `IDataMigration<BaseContext>` can run for a derived `ShopContext`.
Use concrete classes with a public parameterless constructor: migrations are
created with `Activator.CreateInstance`, not resolved from dependency injection.

On this branch, constructing a `DataMigrator` checks all compatible types
in the selected assembly before any migration runs. An abstract or open
generic migration, a missing public parameterless constructor, a duplicate
ID, or a null, blank or oversized ID raises `InvalidOperationException`.
Omit `[MigrationId]` to use the class name. Discovery does not run constructors;
exceptions from constructor bodies still occur at execution time.

| API | Result |
| --- | --- |
| `GetAppliedMigrationsAsync(token)` | Recorded IDs that also exist among the migrations discovered by this migrator. |
| `GetPendingMigrationsAsync(token)` | Ordered IDs the migrator would run, without applying them. |
| `MigrateAsync(token)` | Executes the pending batch and returns the IDs it ran, not the entire history. |
| `MigrationsAssembly` | The assembly selected for discovery. |

Each async method accepts an optional `CancellationToken` and returns
`Task<IEnumerable<string>>`. Pass the token through to queries and other
asynchronous operations in `ApplyAsync`.

`__DataMigrationHistory` has one primary key, `MigrationId`, with a maximum
length of 150 characters. It does not store an assembly name, context name,
timestamp, or checksum. To see the complete history, including IDs no longer
present in the deployed code, query the table directly:

```sql
SELECT MigrationId
FROM __DataMigrationHistory
ORDER BY MigrationId;
```

Both libraries on this branch match and sort IDs using **case-sensitive
ordinal comparison** (`StringComparer.Ordinal`). The order of applied and
pending IDs does not depend on the process culture or the database's sort
order. The SQL query above uses the database collation, so its display order
can differ. The database still enforces primary-key uniqueness under its own
collation. Do not use IDs that differ only by case or accents.

Use zero-padded prefixes such as `D0009` and `D0010`, and make IDs unique
across all migrations sharing the table. Each migrator resumes after the last
recorded ID in its local sequence. It does not fill gaps. If `D0003` has
already run, adding `D0002` later can leave it unapplied. Append `D0004`
instead. Preserve a renamed class's original ID with `[MigrationId("...")]`.

**Before upgrading from culture-dependent ordering**, compare the old and
new `GetPendingMigrationsAsync()` results against a copy of the deployed
database for each migration assembly. Check the order as well as the IDs:
for example, `Z_Start` now sorts before `a_Update`. If a needed migration
would be skipped or run out of sequence, stop and plan a new corrective
migration after the last applied ID. Do not renumber released IDs or edit
history to force a replay.

## Migrations in a separate assembly

Set `MigrationAssembly` to a **loadable assembly name**, not a file path or
namespace. For example, a `Shop.DataChanges` class library can reference the
project containing `ShopContext`. Reference both projects from the application
so the migration assembly is available at runtime.

For EF Core, configure the assembly when registering the context:

```csharp
builder.Services.AddDbContext<ShopContext>(options =>
    options.UseSqlServer(connectionString)
           .UseDataMigrations(m => m.MigrationAssembly = "Shop.DataChanges"));
```

For EF6, pass it to the constructor:

```csharp
var migrator = new DataMigrator(db, new DataMigrationOptions
{
    MigrationAssembly = "Shop.DataChanges"
});
await migrator.MigrateAsync();
```

An explicit assembly **replaces** the default search location. To run both
sets, create separate migrators and choose the order yourself. The following
EF Core example uses the default `UseDataMigrations()` registration and runs
both assemblies in one transaction.

```csharp
static async Task ApplyBothAsync(ShopContext db, CancellationToken token)
{
    await using var transaction = await db.Database.BeginTransactionAsync(token);

    await db.DataMigrator().MigrateAsync(token);
    var external = new DataMigrator(db, new DataMigrationOptions
    {
        MigrationAssembly = "Shop.DataChanges"
    });
    await external.MigrateAsync(token);

    await transaction.CommitAsync(token);
}
```

## Transactions and deployment

### Before a production run

1. **Verify the deployment.** Migration constructors and `ApplyAsync` run
   inside the host process with its permissions. Ship reviewed assemblies
   with the release. Never take `MigrationAssembly` from request data or
   other untrusted input. Before applying changes, check `MigrationsAssembly`
   and compare the ordered `GetPendingMigrationsAsync()` result with the
   release plan for the target database. Stop on an unexpected assembly,
   ID or order. The preview does not reserve the batch: `MigrateAsync()`
   reads history again.
2. **Rehearse with the deployment identity.** Have the schema owner provision
   the application tables and `__DataMigrationHistory` first. Grant the runner
   `SELECT` and `INSERT` on history and only the operations the reviewed
   migrations need on application data. Test with those grants in staging:
   EF6's `CreateDatabaseIfNotExists` initializer and provider-specific
   operations may require additional permissions. Keep deployment privileges
   separate from the application's normal database account.
3. **Record the outcome outside the history table.** Log the release ID,
   a non-sensitive target identifier, planned IDs, IDs returned by
   `MigrateAsync()`, duration and outcome. For a caller-owned transaction,
   record success only after commit. Exclude connection strings and row data.

### Transaction behavior

- **Use a dedicated context.** When migrations are pending, `MigrateAsync`
  throws `InvalidOperationException` if the context has unsaved changes,
  even when automatic change detection is disabled. It does not save or
  detach those changes. If nothing is pending, it returns an empty result
  without disturbing tracked work. On a clean context, the migrator detaches
  tracked entities before each migration. Query the data you need inside
  each migration rather than relying on tracked state.
- **One batch, one transaction.** When work is pending and the context has no
  current transaction, the migrator starts one and commits after the full
  batch succeeds. On failure, the exception propagates and disposing the
  uncommitted transaction rolls back database changes and history rows on
  transactional providers.
- **An existing transaction belongs to the caller.** Commit it only after
  all operations succeed. If `MigrateAsync` throws, roll back the entire
  transaction or dispose it without committing. Do not catch a duplicate-key
  error and commit earlier writes. After rollback, use a fresh context to
  verify persisted data and history before retrying.
- **Cancellation is cooperative.** `MigrateAsync` checks the token before
  planning, before each migration and immediately before commit. It passes
  the token to callbacks and asynchronous database writes. If cancellation
  stops the batch, the migrator rolls back its own transaction; roll back
  a caller-owned transaction yourself. Once commit starts, the migrator
  does not interrupt it. If the outcome is uncertain, check history and
  business rows from a fresh context before retrying.
- **Concurrent attempts can run the same code.** Two runners can both see
  the same pending ID. On SQL Server, if one commits first, the other's
  insert into `__DataMigrationHistory` fails with a duplicate primary key.
  The exception propagates. Rolling back the losing transaction undoes its
  data changes, including earlier `SaveChangesAsync` calls on that transaction.
  The history key does not prevent `ApplyAsync` from running twice or undo
  external effects such as sending email. Prefer one deployment runner per
  database when possible.
- **Correct data with another migration.** The interface defines `ApplyAsync`
  only. There is no automatic down migration for committed data changes.

## Examples in this repository

- [EF Core migrations](test/Extensions.EntityFrameworkCore.Database/DataMigrations) show a base-context migration, explicit IDs, and SQL Server identity inserts.
- [EF Core integration tests](test/Extensions.EntityFrameworkCore.DataMigraton.Test/ApplyMigrationsTest.cs) cover SQL Server, InMemory, external assemblies, and transaction rollback.
- [EF Core schema upgrade](test/Extensions.EntityFrameworkCore.DataMigraton.Test/SchemaUpgradeTest.cs) adds history to a populated database and backfills only missing currencies.
- [EF6 integration tests](test/Extensions.EntityFramework.DataMigraton.Test/ApplyMigrationsTest.cs) show history tracking and caller-owned transactions.
- [Shared planning tests](test/Shared/MigrationPlanTest.cs) show how both libraries handle gaps, unrelated history and case differences.

## License

[MIT](LICENSE)