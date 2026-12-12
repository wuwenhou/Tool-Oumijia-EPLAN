# MILESTONE M1 — Windows Catalog Client Version Implementation

- **Agent:** AGENT-01 (Windows), VMware VM `DESKTOP-SF4TGUV`
- **Repository:** `wuwenhou/Tool-Oumijia-EPLAN`
- **Base:** `8d4ea6f94a884295e70794984f883ae080f1d914` (PHASE 1.21 Windows client version audit; `origin/agent/phase1-21-windows-version-audit`)
- **Branch:** `agent/m1-cross-platform-version-compatibility`
- **Date:** 2026-12-12
- **Type:** implementation milestone. No HTTP/backend connectivity, no API/backend change, no product version change, no installer/release publish, no merge to main.

> Cross-repository note: AGENT-02 implements the matching Backend milestone separately.
> The shared fixture must be byte-identical in both repositories; Windows cannot verify
> the other repository from this clone. Coordinator must compare both files after both
> branches are ready.

## 1. Deliverables and file/line references

| # | Deliverable | Location |
|---|---|---|
| 1 | Strict reusable .NET parser | `src/Oumijia.EdzReader/Catalog/CatalogClientVersion.cs:27` (type), `:59` (`TryParse`), `:119` (`Compare`), `:124` (`CompareTo`) |
| 2 | Fixture-driven tests | `tests/Oumijia.EdzReader.Tests/Program.cs:28` (entry), `:38` (fixture SHA), `:112` (numeric regression), `tests/Oumijia.EdzReader.Tests/Oumijia.EdzReader.Tests.csproj:14-15` (fixture linked) |
| 3 | Separate catalog-version metadata mechanism | `CatalogClientVersion.props:11` (default `UNASSIGNED`), `:34` (build validation), `:43` (`AssemblyMetadata`); import `src/Oumijia.EdzReader/Oumijia.EdzReader.csproj:29-30` |
| 4 | Release→catalog mapping documentation, `0.7.3` UNASSIGNED | `docs/CATALOG-CLIENT-VERSION.md`; product version unchanged at `src/Oumijia.EdzReader/Oumijia.EdzReader.csproj:11` |
| 5 | Compatibility and integration-boundary documentation | `docs/CATALOG-CLIENT-VERSION.md` §2, §6, §7, §10; `docs/BUILD.md` catalog section |
| 6 | Milestone report | this file |

Runtime metadata reader: `src/Oumijia.EdzReader/Catalog/CatalogClientVersionConfiguration.cs:11`
(type), `:32` (`IsAssigned`), `:36` (`TryGetAssigned`, fail closed).

## 2. Shared fixture

- Path: `tests/fixtures/catalog_client_version_fixtures.v1.json`
- Source: Backend repository `wuwenhou/oumijia-edz-python`, commit
  `d749757b4ad014dea52f45f7e26fa29967761639`, same path. Extracted with
  `git show FETCH_HEAD:tests/fixtures/catalog_client_version_fixtures.v1.json` (binary-safe
  redirection) and copied byte-for-byte; not reconstructed or edited.
- Size: 2 842 bytes; UTF-8 **without BOM**, LF, one trailing newline.
- **SHA-256: `0b92bf64bba69e6c00c1e4600010981c4d4410fe9cb9dbc86cc044e8848be9da`** (matches expected).
- `.gitattributes` adds `tests/fixtures/*.json text eol=lf` so Windows checkout (`core.autocrlf=true`)
  preserves LF.
- Coordinator must compare it byte-for-byte with AGENT-02's file at the same path after both branches are ready.

## 3. Test results

Harness: `tests/Oumijia.EdzReader.Tests` (.NET Framework 4.8, x64 console; the repository had no test framework at this base, so the smallest console harness was added).

```powershell
dotnet build tests/Oumijia.EdzReader.Tests/Oumijia.EdzReader.Tests.csproj -c Release
tests/Oumijia.EdzReader.Tests/bin/Release/net48/Oumijia.EdzReader.Tests.exe
```

**Result: `TOTAL=124 PASS=124 FAIL=0`** (exit 0). Log: `artifacts/m1-test-output/tests.log`.

Coverage from the fixture and regressions:
- 4 valid records: parse, error `None`, exact components, canonical round-trip.
- 19 invalid records: rejection, `version == null`, matching failure category, `Parse` throws.
- 5 comparisons: `CompareTo` and static `Compare` sign match `expected_order`.
- Required regressions: `0.10.0.0 > 0.8.0.8`; additional leading-zero, whitespace, full-width digit and build-overflow variants not duplicated in the fixture; equals/hash consistency.
- Metadata: `ToolProductVersion=0.7.3`, `CatalogClientVersion=UNASSIGNED`, `IsAssigned=false`, `TryGetAssigned=false`, value is not `0.0.0.0`, `Describe()` starts with `NOT_ENABLED`.

## 4. Builds

| Build | Result |
|---|---|
| `dotnet build src/Oumijia.EdzReader/Oumijia.EdzReader.csproj -c Release` (net48) | **PASS**, 0 warning / 0 error |
| `dotnet build src/Oumijia.EplanUi/Oumijia.EplanUi.csproj -c Release -p:EplanApiDir="…\2022.0.3\Bin" -p:EplanApi2022=true` | **PASS**, 0/0 |
| `dotnet build src/Oumijia.EplanAddIn/Oumijia.EplanAddIn.csproj -c Release -p:EplanApiDir="…\2022.0.3\Bin" -p:EplanApi2022=true` | **PASS**, 0/0 |
| `dotnet build src/Oumijia.EdzReader/Oumijia.EdzReader.csproj -c Release -p:EplanTargetFramework=net481` | **PASS**, 0/0 |
| net481 build of `Oumijia.EplanUi` / `Oumijia.EplanAddIn` | **SKIP** — EPLAN 2026 API (`C:\Program Files\EPLAN\Platform\2026.0.3\Bin`) is not installed on this VM |

Build-time metadata gate (verified manually):

| Value | Result |
|---|---|
| none (default) | PASS, metadata `UNASSIGNED`, enabled `false` |
| `1.2.0.0` | PASS |
| `01.2.0.0` | **FAIL** as required: canonical format error |
| `2147483648.0.0.0` | **FAIL** as required: component exceeds 2147483647 |

## 5. Packaging validation

No release artifact was created or published.

- Syntax parse of all 12 `tools/**/*.ps1` files: **12 parsed, 0 syntax errors**.
- `tools/install-all/Test-EplanTargets.ps1` fixture: **PASS** ("Discovery/deduplication, ambiguous/explicit/single/unknown target tests PASS").
- `pack.ps1` was **not** run because it writes release output.

## 6. Version state confirmation

- Tool product version remains **`0.7.3`** in all three `.csproj` files (unchanged).
- DLL assembly/file version behavior is unchanged (still derived by MSBuild from `<Version>`).
- Catalog client version is **`UNASSIGNED` / `NOT_ENABLED`**; `0.0.0.0` is not used as an assignment.
- Tool `0.7.3` is **not** registered as a supported catalog client.
- No Windows-side copy of the Backend production allowlist was added.

## 7. Changed files

See `artifacts/M1-SHA256-MANIFEST.txt` for the SHA-256 of every committed changed file.
Files: `.gitattributes` (LF rule for the shared fixture); `CatalogClientVersion.props`; `src/Oumijia.EdzReader/Oumijia.EdzReader.csproj`;
`src/Oumijia.EdzReader/Catalog/CatalogClientVersion.cs`;
`src/Oumijia.EdzReader/Catalog/CatalogClientVersionConfiguration.cs`;
`tests/fixtures/catalog_client_version_fixtures.v1.json`;
`tests/Oumijia.EdzReader.Tests/Oumijia.EdzReader.Tests.csproj`;
`tests/Oumijia.EdzReader.Tests/Program.cs`;
`docs/CATALOG-CLIENT-VERSION.md`; `docs/BUILD.md`; this report;
`artifacts/m1-test-output/tests.log`.

## 8. Unresolved integration items

1. Backend supported-client/schema matrix is not available in this repository; mapping cannot be finalized until AGENT-02's branch is published.
2. API DTO field names/enums are not frozen; no HTTP adapter was written.
3. Fixture byte-identity across repositories must be checked by Coordinator.
4. The actual Windows/.NET SQLite provider remains unselected; this milestone adds no database provider.
5. net481 EPLAN 2026 add-in build could not be exercised on this VM.

No policy ambiguity blocked the implementation: the grammar and fail-closed rules are explicit.

## 9. Delivery record

- Base SHA: `8d4ea6f94a884295e70794984f883ae080f1d914`.
- Implementation commit SHA: `6618a2f4da4897b03de35e11f55c19599c3a36a5`.
- Remote HEAD verification after pushing the implementation commit:
  `git ls-remote origin refs/heads/agent/m1-cross-platform-version-compatibility`
  → `6618a2f4da4897b03de35e11f55c19599c3a36a5`.
- This report was then finalized (delivery record + fixture-source notes) in a documentation-only follow-up commit; the branch tip after that commit is the value returned by `git ls-remote` and reported on Issue #7.
- Shared fixture source commit: `d749757b4ad014dea52f45f7e26fa29967761639` (Backend repository).
