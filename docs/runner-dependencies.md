# Building and release verification

Use the SDK selected by `global.json` (11.0.101, rolling forward to the latest 11.0.1xx patch), with both the .NET 10 and .NET 11 runtimes installed for the inspector and tests. An older 10.0.1xx compiler cannot load Storage's source generator. Every dependency comes from NuGet.org, including Storage 2.1.0 and Domain 1.1.0.

`dependency-source.json` records the source revision, archive hash and signed content hash of the published Domain package and the three Storage packages. The checks refuse any other source, version or changed byte. Storage has separate .NET 10 and .NET 11 assemblies, and the runtime-copy check requires the one that matches each target.

```bash
python3 scripts/check-runner-dependencies.py
export NUGET_PACKAGES="$(mktemp -d)"
export NUGET_HTTP_CACHE_PATH="$(mktemp -d)"
dotnet restore Boutquin.MarketData.slnx --configfile nuget.ci.config --locked-mode --no-http-cache
python3 scripts/check-runner-dependencies.py --packages "$NUGET_PACKAGES"
dotnet build Boutquin.MarketData.slnx -c Release --no-restore
dotnet test Boutquin.MarketData.slnx -c Release --no-build --no-restore
dotnet format Boutquin.MarketData.slnx --verify-no-changes --no-restore
```

CI repeats cold restore, provenance, build, tests, formatting and documentation checks on Linux, macOS and Windows. Package inspection checks all twelve packages, XML docs, dependency versions, matching portable PDBs, public SourceLink, and actual assembly version `3.0.0.0`, file version matching the package core (`3.1.0.0` for 3.1.0), and informational version containing the exact source commit.

Release archives are built once from the exact public source commit, qualified, and frozen in a SHA-256 manifest. The publication workflow accepts an exact stable `vMAJOR.MINOR.PATCH` or numeric `vMAJOR.MINOR.PATCH-rc.N[.N…]` tag and manifest hash, downloads that release's original assets, verifies source and package identities, and uploads those same bytes to NuGet.org. It never repacks a qualified identity. NuGet's repository signature is subsequently checked along with equality of every original package payload entry. Existing RC archives remain immutable.

The publisher authenticates to NuGet.org with trusted publishing: the job's GitHub OIDC token, issued for the `release` environment, is exchanged for a one-hour API key, so no long-lived key is stored. Each release follows the same order. Date the `CHANGELOG.md` section and align the README version and tag links before the source push; `python3 scripts/check-release-docs.py <version>` enforces this, and the publication workflow runs it against the tagged source for stable tags. Run the verification workflow on the public source, create the tag and release assets, then dispatch the publisher. Publish MarketData before Adapter, verify signed public payload equality and cold public consumption from an empty package folder (a populated global NuGet cache can silently serve a different build of the same version), then release the Adapter. Never rebuild sealed packages.

Start qualification with empty package and HTTP caches and a locked restore. Earlier candidates retain their original configuration and source revisions.

At a stable release boundary, `python3 scripts/check-api-release-baseline.py --release` must pass: every public package has a fingerprinted shipped API snapshot and no pending declarations. Ordinary development checks permit pending declarations until release promotion.
