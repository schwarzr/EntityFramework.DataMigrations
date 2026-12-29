# Coding Agent Instructions

`Extensions.DataMigration.slnx` contains two libraries for applying data changes
separately from database schema migrations.

## Repository layout

- `src/Extensions.EntityFramework.DataMigration` targets EF6 on `net472` and `netstandard2.1`. It uses a separate `DataMigrationContext` for migration history.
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
- Run the full suites on Windows with SQL Server LocalDB. The EF6 suite runs on .NET Framework 4.7.2 and .NET 11 to exercise the `net472` and `netstandard2.1` library assets, respectively. The EF Core suite also exercises the InMemory provider.
- For LocalDB tests, inherit from `LocalDbTest` and use `LocalDbConnectionString` for all contexts in the test. Dispose contexts and service providers inside the test so xUnit can drop its database during teardown.

```powershell
dotnet build .\Extensions.DataMigration.slnx
sqllocaldb start mssqllocaldb
dotnet test .\test\Extensions.EntityFramework.DataMigraton.Test
dotnet test .\test\Extensions.EntityFrameworkCore.DataMigraton.Test
```

## CI and packaging

The EF6 and EF Core projects use `FullValidationBaselineVersion` and
`CoreValidationBaselineVersion` from `Directory.Build.props`, respectively.
Keep each baseline on the package's current major version.
The EF6 `6.5.0` comparison excludes only the retired `net462` asset.
`netstandard2.1` remains covered. Once the first `net472` release is
published, use it as the EF6 baseline and remove the exclusion.

- `SignAssembly=true` uses the `.snk` file to strong-name the assemblies
  inside the package. It does not authenticate the package publisher.
- Neither pipeline author-signs the `.nupkg`. NuGet.org adds a
  [repository signature](https://learn.microsoft.com/en-us/nuget/reference/signed-packages-reference)
  after upload, not an author signature.
- Both pipelines enable [SDK package validation](https://learn.microsoft.com/en-us/dotnet/fundamentals/apicompat/package-validation/overview)
  by default. It checks API compatibility against the baseline and across
  compatible targets, not signatures. The local pack commands below do
  not enable these checks by default.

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

### First stable EF Core 11 release

1. Check the [EF Core package versions on NuGet.org](https://api.nuget.org/v3-flatcontainer/extensions.entityframeworkcore.datamigration/index.json)
   against `CoreValidationBaselineVersion`. If a stable 11.x release exists,
   use it as the baseline and leave validation enabled. A feed error is not
   evidence that the baseline is missing.
2. Only if no stable 11.x release exists, clear **Enable package validation**
   in **Run pipeline** for that EF Core run only. Record the exception and
   approver. This skips all SDK package validation. Before Publish, review
   the public API changes against the last stable release, inspect the
   `net11.0` assembly and check the `.nuspec` dependencies. Do not use a
   10.x validation baseline or disable EF6 validation.
3. Once the first stable 11.x package is available, align
   `CoreValidationBaselineVersion` with its published version if needed.
   Run the EF Core Build stage with validation enabled and record the
   successful pack against that baseline. No second Publish is needed.

### Azure DevOps release controls

Resource owners must verify these controls in Azure DevOps, not just in YAML.
`DownloadSecureFile@1` runs at the start of Build. Starting Publish manually
does not authorize signing or replace an independent approval.

1. Under **Pipelines > Library > Secure files**, select `signkey-ef-datamigrations.snk`.
   Restrict **Security** roles to the designated maintainers. In **Pipeline
   permissions**, authorize only the EF6 and EF Core release pipelines, not
   open access. Review any classic pipelines separately.
2. In the file's **Approvals and checks**, restrict **Branch control** to
   approved, protected `refs/heads/...` branches. Reject unknown protection
   status. Configure signing approval here if required. These checks gate
   the entire Build stage, including tests. Use the local build and test
   commands above for validation without signing access.
3. Under **Pipelines > Environments > Production**, verify pipeline access,
   branch control and publication approvers separately. For independent
   review, disable self-approval. Record the source commit, run ID and check
   results for both resources before release, never the key or secret values.

See [Secure files](https://learn.microsoft.com/en-us/azure/devops/pipelines/library/secure-files)
and [Approvals and checks](https://learn.microsoft.com/en-us/azure/devops/pipelines/process/approvals).

### Release record and package verification

Keep one record per release. These are manual checks, not pipeline gates.

1. On NuGet.org, verify that the pipeline's [API key](https://learn.microsoft.com/en-us/nuget/nuget-org/scoped-api-keys)
   can push only new versions of its package ID. Record the scope, expiry
   and rotation owner. Rotate before expiry and update the secret `NuGetApiKey`
   variable. Never record the key itself.
2. Link the successful Build run and record its run ID, source commit and test
   result. Record `EnablePackageValidation`, the baseline version from that
   commit and the validation result. If skipped, record the reason and approver.
3. Download that run's `packages` artifact. Inspect the `.nupkg` as a ZIP:
   compare the `.nuspec` ID and version with the intended package and build
   number, and `lib` folders with the targets listed above. Record the ID,
   version, targets, filename and SHA-256 from `Get-FileHash -Algorithm SHA256`
   on the `.nupkg`, not the artifact ZIP or `.snupkg`.
4. Before approving Publish, download `packages` again from the recorded run.
   Stop if the run, filename or digest differs, or if the push pattern matches
   anything other than the one approved `.nupkg`. Publish from that same run
   without rebuilding. Link the deployment result and NuGet.org package version
   to the record. Repository signing changes the uploaded file's digest.

### Dependency review

`Directory.Build.props` sets `NuGetAuditMode=all` so [NuGet restore](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages)
checks direct and transitive dependencies on every target. Central transitive
pinning controls versions, not audit coverage.

- The release owner reviews restore output, including test project warnings.
  Link the results in the release record. If advisory data is unavailable
  (`NU1900` or `NU1905`), treat the review as incomplete. Restore access and
  rerun restore before approving publication.
- Record any exception with the affected package and advisory, rationale,
  responsible maintainer, approver and expiry date. Reassess before expiry;
  do not disable auditing or relax the repository's warning policy.
- The SDK and versioning tool can change between builds. Record the exact
  SDK and `Codeworx.PackageVersion` versions from the Build run's SDK and
  tool installation logs, not `11.x` or versions from a local checkout.
