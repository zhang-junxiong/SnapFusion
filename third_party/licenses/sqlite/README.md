# SQLite distribution notices

Audited on 2026-11-07 before adding the package reference. Ship this directory with SnapFusion distributions that contain the history feature. License texts are unmodified copies, with their official origins and SHA-256 fingerprints in `license-source-evidence.json`; exact downloaded package fingerprints and inspected archive contents are in `package-evidence.json`.

Audited nuspec dependency graph:

| Package | Version | Declared license |
|---|---|---|
| Microsoft.Data.Sqlite | 10.0.14 | MIT |
| Microsoft.Data.Sqlite.Core | 10.0.14 | MIT |
| SQLitePCLRaw.bundle_e_sqlite3 | 2.1.13 | Apache-2.0 |
| SQLitePCLRaw.core | 2.1.13 | Apache-2.0 |
| SQLitePCLRaw.provider.e_sqlite3 | 2.1.13 | Apache-2.0 |
| SQLitePCLRaw.lib.e_sqlite3 | 2.1.13 | Apache-2.0 wrapper/package; underlying SQLite is public domain |
| System.Memory | 4.5.3 | MIT |

The actual .NET 10 restore contains six packages: both Microsoft.Data.Sqlite packages and all four SQLitePCLRaw packages. System.Memory 4.5.3 is removed by the SDK's framework package pruning (`packagesToPrune.System.Memory` is `(,5.0.32767]`). `restored-graph.json` records the exact restored graph and archive SHA-512 values. The two System.Memory 4.5.3 license files remain as audit references; that old package binary is not selected for this target. The framework itself supplies System.Memory.

The selected Windows x64 native asset is `runtimes/win-x64/native/e_sqlite3.dll`. Microsoft.Data.Sqlite and SQLitePCLRaw packages declare licenses in their exact NuGet nuspecs but contain no separate LICENSE/NOTICE files, so these reviewed texts must be copied explicitly during publishing. System.Memory's reference LICENSE and THIRD-PARTY-NOTICES were extracted from its exact 4.5.3 package.

The SQLitePCLRaw `v2.1.13` upstream GitHub tag returned HTTP 404, and the exact NuGet nuspec does not identify a source commit. The exact packages' Apache-2.0 license expressions were verified. The Apache license and applicable NOTICE are pinned to upstream commit `ed046114d5a30534e13294d94d78eb73de896ad4`; the preceding `v2.1.12` full NOTICE is also retained from commit `ca835d21508bff43121c65081035840ac5006c4c` as a conservative reference appendix. The prior NOTICE includes generic SQLCipher/OpenSSL sections; neither SQLCipher nor OpenSSL is a dependency of this selected e_sqlite3 graph. This evidence does not claim that an exact 2.1.13 source tag was verified.

NuGet archives contained `.signature.p7s`; this audit did not run signature validation. SHA-256 values fingerprint the downloaded evidence and do not substitute for signature validation. The JSON audit's restore note describes the earlier pre-implementation audit; the actual restored graph and release assets must be checked by the build/publish validation.

Official package and usage sources:

- https://www.nuget.org/packages/Microsoft.Data.Sqlite/10.0.14
- https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/custom-versions
- https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/async
- https://devblogs.microsoft.com/dotnet/nuget-package-pruning-in-dotnet-10/
- https://sqlite.org/copyright.html

No source or binaries were obtained from, extracted from, or derived from commercial screenshot products.
