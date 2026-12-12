# M2 — Windows SQLite Provider Compatibility (measured on the VMware VM)

- **Agent:** AGENT-01 (Windows), VMware VM `DESKTOP-SF4TGUV`, Windows 10 IoT Enterprise LTSC 2021 build 19044, x64.
- **Tool source:** `wuwenhou/Tool-Oumijia-EPLAN` @ `d41233c04754c8a3d3952988f317a59bc435f7e9` (M2 base).
- **Type:** test/prototype evidence only. No provider was added to a production Tool project.

## 1. Tool target frameworks and constraints

| Fact | Value | Source |
|---|---|---|
| Target framework | `net48` default, `net481` switch for EPLAN 2026 API | `src/*/*.csproj` (`EplanTargetFramework`) |
| Platform | x64 only | `PlatformTarget=x64` in all three projects |
| Host | EPLAN add-in runs in EPLAN's x64 .NET Framework AppDomain | `docs/ARCHITECTURE.md` |
| Existing SQLite dependency | **none** | recursive search of `src/`, `tools/`, `tests/`, `installer/` → 0 matches |

The Tool itself has no SQLite provider. The provider must therefore be selected for a **future** local-catalog implementation, not for an existing one.

## 2. Measured provider matrix

All probes ran on the VM. Logs are in `artifacts/m2-evidence/`.

| Candidate | Managed assembly / native | Native SQLite | FTS5 | unicode61 | trigram | Evidence |
|---|---|---|---|---|---|---|
| EPLAN host runtime (not the Tool provider) | `System.Data.SQLite 1.0.94.0` + `SQLiteu.dll` | **3.8.6** | **No** (`ENABLE_FTS3` only) | No | No | `host-provider-probe.log` |
| `System.Data.SQLite.Core 1.0.119` | `System.Data.SQLite 1.0.119.0` + x64 `SQLite.Interop.dll` | **3.46.1** | **No** | No | No | `system-data-sqlite-probe.log` |
| `Microsoft.Data.Sqlite 8.0.11` + `SQLitePCLRaw.bundle_e_sqlite3 2.1.6` | `Microsoft.Data.Sqlite 8.0.11.0` + `e_sqlite3.dll` | **3.41.2** | **Yes** (`ENABLE_FTS5`) | **Yes** | **Yes** | main harness `provider-results.json` |

Observed host compile options: `ENABLE_COLUMN_METADATA;ENABLE_FTS3;ENABLE_LOAD_EXTENSION;ENABLE_MEMORY_MANAGEMENT;ENABLE_RTREE;ENABLE_STAT4;HAS_CODEC;SOUNDEX;THREADSAFE=1;WIN32_MALLOC`.
Observed `System.Data.SQLite.Core 1.0.119` options include `ENABLE_FTS3`, `ENABLE_DBSTAT_VTAB`, `ENABLE_STAT4`, `HAS_CODEC` but **no** `ENABLE_FTS5`.
Observed `e_sqlite3` options include `ENABLE_FTS5`, `ENABLE_FTS4`, `ENABLE_SNAPSHOT`, `DEFAULT_FOREIGN_KEYS`.

**Conclusion:** the only candidate that satisfies the local-catalog FTS5 requirement is the `Microsoft.Data.Sqlite` + `SQLitePCLRaw.bundle_e_sqlite3` family. The EPLAN host provider and `System.Data.SQLite.Core 1.0.119` cannot be used for FTS5. Final provider selection still depends on the 3M benchmark in `docs/research/M2-3M-BENCHMARK-REPORT.md`.

## 3. Native deployment and packaging

- `Microsoft.Data.Sqlite` is managed; `SQLitePCLRaw.bundle_e_sqlite3 2.1.6` supplies the native `e_sqlite3.dll` (1 691 648 bytes in the x64 Release output).
- Deployment is xcopy: the managed DLLs plus `e_sqlite3.dll` must be in the add-in/shared runtime folder. No machine-wide install, registry entry or service is required.
- Offline installation works after the NuGet packages are restored once at build time: the output folder is self-contained. The runtime never downloads a provider.
- x64 is the only relevant architecture for the Tool; the package also ships other architectures, which the installer does not need.
- `System.Data.SQLite.Core` would require shipping `SQLite.Interop.dll` in an `x64\` subfolder; it is rejected because FTS5 is absent.

## 4. Licensing

| Package | License |
|---|---|
| `Microsoft.Data.Sqlite` / `Microsoft.Data.Sqlite.Core` | MIT |
| `SQLitePCLRaw.core`, `bundle_e_sqlite3`, `lib.e_sqlite3`, `provider.dynamic_cdecl` | Apache-2.0 |
| SQLite itself (`e_sqlite3`) | Public domain |
| `System.Data.SQLite.Core` | SQLite public-domain terms (package `licenseUrl` = sqlite.org/copyright) |

MIT/Apache-2.0/public-domain are compatible with the Tool's private distribution. Attribution of the Apache-2.0 bundle is required in the installer/docs when the provider is actually shipped.

## 5. EPLAN / net48 integration notes

- The provider is pure .NET Framework 4.8 x64 and has no EPLAN dependency, so it can run inside the add-in process.
- EPLAN loads the add-in into its own AppDomain; the native `e_sqlite3.dll` must be resolvable from the add-in folder (same folder as the managed DLLs). This is a deployment-path requirement, not tested in this milestone.
- The add-in runs on EPLAN's UI thread; long catalog sync/import work must stay off the UI thread (existing architecture rule).
- The test harness does **not** reference EPLAN assemblies, so these results are provider/runtime evidence, not Tool integration evidence.

## 6. Recommendation

1. Use `Microsoft.Data.Sqlite 8.0.11` + `SQLitePCLRaw.bundle_e_sqlite3 2.1.6` (SQLite 3.41.2) as the only measured FTS5-capable candidate.
2. Do not use the EPLAN host SQLite runtime or `System.Data.SQLite.Core 1.0.119`.
3. Keep the provider out of production Tool projects until the 3M benchmark and a separate owner-approved integration task.
4. Before shipping, repeat the provider probe in the actual EPLAN add-in process and confirm native DLL resolution from the add-in folder.
