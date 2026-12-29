# Coding Agent Instructions

`Extensions.DataMigration.slnx` contains two libraries for applying data changes
separately from database schema migrations.

## Repository layout

- `src/Extensions.EntityFramework.DataMigration` targets EF6 on `net462` and `netstandard2.1`. It uses a separate `DataMigrationContext` for migration history.
- `src/Extensions.EntityFrameworkCore.DataMigration` targets EF Core 11 on `net11.0`. It maps migration history into the application's `DbContext`.
- `test` contains the xUnit suites, sample contexts, shared entities, and external migration assemblies.

`DataMigrator` discovers `IDataMigration<TContext>` implementations in the
context assembly or a configured migration assembly. It orders migrations by
`MigrationIdAttribute` or, if omitted, the class name. Keep existing IDs stable:
renaming a class without an explicit ID changes its identity in migration history.
When changing shared behavior, check both implementations, especially how they
handle caller-owned transactions.

## Development and testing

- Before loading skills, run `apm lock` if `apm.lock.yaml` is missing, then `apm install --frozen`.
- Use local .NET tools rather than global ones. Library target frameworks are defined in `Directory.Build.props` and NuGet versions in `Directory.Packages.props`. Library builds enforce StyleCop and treat warnings as errors.
- Run the full suites on Windows with SQL Server LocalDB and the .NET Framework 4.7.2 runtime for EF6 tests. The EF Core suite also exercises the InMemory provider.

```powershell
dotnet build .\Extensions.DataMigration.slnx
sqllocaldb start mssqllocaldb
dotnet test .\test\Extensions.EntityFramework.DataMigraton.Test
dotnet test .\test\Extensions.EntityFrameworkCore.DataMigraton.Test
```

## CI and packaging

The EF6 and EF Core projects use `FullValidationBaselineVersion` and
`CoreValidationBaselineVersion` from `Directory.Build.props`, respectively.
Keep each baseline on the package's current major version. Both pipelines
validate signed packages by default. For the first release of a new major,
clear **Enable package validation** in **Run pipeline** until the baseline
is published.

```powershell
dotnet pack .\src\Extensions.EntityFramework.DataMigration -c Release
dotnet pack .\src\Extensions.EntityFrameworkCore.DataMigration -c Release
```

`azure-pipelines-full.yml` releases EF6 independently of the EF Core pipeline
in `azure-pipelines.yml`. Both use `deploy/nuget-stages.yml`. Build runs the
tests and publishes `packages` and `symbols` artifacts. Manually start Publish
to push that run's packages to NuGet.org through the `Production` environment.
Each pipeline needs access to the `signkey-ef-datamigrations.snk` secure file
and a secret `NuGetApiKey` variable.

Use explicit `PowerShell@2` tasks rather than `script`, `powershell`,
or `pwsh` shortcuts. For CI/CD or Azure changes, verify current guidance with
the `microsoft-docs` and `microsoft-code-reference` skills when available.
