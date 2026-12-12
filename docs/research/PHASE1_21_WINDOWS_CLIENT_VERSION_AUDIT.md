# PHASE 1.21 — Windows Client Version Audit

- **Agent:** AGENT-01 (Windows)
- **Repository:** `wuwenhou/Tool-Oumijia-EPLAN`
- **Branch:** `agent/phase1-21-windows-version-audit`
- **Base:** `acdd0a9f3d1f88d4cb879e3a4380528dc60b4374` (verified identical to `main` at handoff)
- **Type:** READ-ONLY audit. Only this research document was created; no source, installer or release file was changed.
- **Scope limit:** the EDZ Library backend contract was not modified; findings are reported to Backend Issue #3.

---

## 1. Current application and client version sources

| Source | Value / mechanism | Location |
|---|---|---|
| Application version (all three projects) | `<Version>0.7.3</Version>` | `src/Oumijia.EdzReader/Oumijia.EdzReader.csproj:11`, `src/Oumijia.EplanAddIn/Oumijia.EplanAddIn.csproj:28`, `src/Oumijia.EplanUi/Oumijia.EplanUi.csproj:12` |
| Changelog / release notes | `[0.7.3] — 2026-11-15`, Keep a Changelog + Semantic Versioning | `CHANGELOG.md:6,9` |
| Git tags | `v0.3.0 … v0.7.1`, `v0.7.3-msi.1` (no plain `v0.7.3` tag) | `git tag -l` |
| Assembly version / file version | Not declared in source; produced by MSBuild from `<Version>` (AssemblyVersion `0.7.3.0`, FileVersion from `<Version>`). Documented manual `csc` example uses `0.6.0.0` | `docs/BUILD.md:47-48` |
| Packaged add-in DLL version | Read at pack time from the built DLL | `tools/pack.ps1:101` |
| Pack-2022 validation | `$Version` parameter `[ValidatePattern('^0\\.\\d+\\.\\d+$')]` default `0.7.0`; expects DLL `FileVersion == $Version + '.0'` | `tools/pack-2022.ps1:5,55-57` |
| Installer / release package | PowerShell installer (`tools/install-all/Install-Tool-Oumijia.ps1`); `VERSION.txt` written by pack | `tools/pack.ps1:99-110` |
| EPLAN host version | Discovered from installed EPLAN variants (`W3u.exe`), unrelated to the catalog client | `tools/install-all/EplanTargets.ps1:14-28` |
| **EDZ catalog client version** | **Does not exist** | — |

The release version is currently `0.7.3`; the .NET assembly/file version is the 4-part form `0.7.3.0`.

## 2. Relevant code paths (file:line)

- `src/Oumijia.EdzReader/Oumijia.EdzReader.csproj:11` — `<Version>0.7.3</Version>`.
- `src/Oumijia.EplanUi/Oumijia.EplanUi.csproj:12` — `<Version>0.7.3</Version>`.
- `src/Oumijia.EplanAddIn/Oumijia.EplanAddIn.csproj:28` — `<Version>0.7.3</Version>`.
- `tools/pack-2022.ps1:5` — release version parameter and its `^0\.\d+\.\d+$` pattern (major fixed to 0, no 4th component here).
- `tools/pack-2022.ps1:55-57` — expects `FileVersion` exactly `$Version + '.0'`; throws otherwise.
- `tools/pack.ps1:101` — reads `FileVersionInfo.GetVersionInfo($stageDll).FileVersion` for `VERSION.txt`.
- `docs/BUILD.md:45-50` — manual `csc` build example with a temporary `AssemblyInfo.cs` (`AssemblyVersion("0.6.0.0")`, `AssemblyFileVersion("0.6.0.0")`).
- `CHANGELOG.md:6` — declares Semantic Versioning.

No `AssemblyInfo.cs` exists in the tree; no `Version.Parse`, `Version.TryParse`, `System.Version`, `Version.CompareTo`, `semver`, `version_tuple` or client-version code exists anywhere in the repository.

## 3. Existing parser and comparison behavior

- There is **no catalog client version parser or comparator**.
- The only version logic is release packaging: the version string is 3-part (`0.7.3`), the DLL file version is 4-part (`0.7.3.0`), and `pack-2022.ps1` enforces that exact relationship with string equality.
- .NET `System.Version` is available in the runtime but is not used by this code.
- Leading zeros, malformed input, overflow and major-version compatibility are therefore **unhandled** (no code path).

## 4. HTTP/API communication behavior

- `src/` contains **no HTTP client** (`HttpClient`, `WebRequest`, `WebClient`, `System.Net.Http`): zero matches.
- The only URLs in the source are EPLAN application links (`src/Oumijia.EplanAddIn/AddIn.cs:34-35`).
- There is no snapshot manifest parsing, no delta batch parsing, no `minimum_client_version` field and no client-version header or JSON field.
- **Exactly what version information is sent to the backend today: none.** The Tool does not communicate with the EDZ Library backend at this commit.

## 5. Tool release version vs catalog client version

They are different concepts and must not be conflated:
- **Tool release version** (`0.7.3`): the installer/product version, used by packaging and the changelog.
- **Catalog client version**: the protocol/capability version a future client sends to the EDZ Library API. It does not exist yet.

A future client could be Tool `0.8.x` while implementing catalog protocol `1.x`; or Tool `0.8.1` could be a bug-fix that keeps the same catalog capability. The backend must key compatibility on the catalog client version, not on the Tool release version.

## 6. Comparison against the proposed D-20 policy

| D-20 proposal | Windows today | Difference / risk |
|---|---|---|
| Exactly four numeric components | Release version is 3-part; DLL file version is 4-part | No client version exists; the 3-part release must be mapped deliberately |
| No leading zeros except `0` | `^0\.\d+\.\d+$` permits `0.07.3` | Packaging input could create `0.07.3.0`; .NET would normalize it numerically |
| Range `0..2147483647` | Not enforced; .NET `Version` uses Int32 and throws on overflow | Must bound at packaging and in the client parser |
| Numeric tuple comparison | Not implemented | `System.Version.CompareTo` is numeric (safe), but `Version.Parse('1.2')` accepts 2 components → must enforce exactly 4 |
| Supported-client matrix | Not implemented | Needs a future client-side and backend-side policy |

Additional .NET-specific risks: `Version.TryParse` accepts 2–4 components and single trailing components like `1.2.3`; it normalizes leading zeros; it throws `FormatException`/`OverflowException` on bad input. A future client must not treat a parse failure as "newest".

## 7. Cross-platform test fixtures needed

Shared fixtures (Backend Python, Worker JS, Windows .NET must agree):
- `0.8.0.8` (canonical, valid).
- `0.10.0.0` vs `0.8.0.8` (numeric ordering; lexical would be wrong).
- `1.2.0.0` vs `1.02.0.0` (leading zero).
- `1.2.0` / `1.2` / `1` (wrong component count).
- `1.2.3.4.5` (too many components).
- `1..2.0` / `.1.2.3` / `1.2.3.` (empty components).
- `x.y.z.w`, `''`, `-1.0.0.0` (malformed).
- `2147483647.2147483647.2147483647.2147483647` (max) and `2147483648.0.0.0` (overflow).
- `0.0.0.0` (minimum).
- Tool release mapping: `0.7.3` → assembly `0.7.3.0`.

Expected: exactly-4-part canonical values compare numerically; malformed/overflow values are rejected identically on every platform.

## 8. Recommendation and unresolved questions

Recommendation:
- Define a separate **catalog client version** with the canonical 4-part format; do not reuse the Tool release version.
- Implement it with a strict parser (exactly 4 components, no leading zeros, bounded Int32) and numeric comparison; never compare strings.
- Until the client talks to the backend, there is nothing to send; when it does, include the catalog client version in every request and handle the "upgrade required" error explicitly.

Unresolved questions:
- Which version is the catalog client version derived from (Tool version, separate constant, or capability set)?
- Who owns the mapping between Tool release and catalog client version?
- Which backend error code should trigger the client upgrade UI?
- Is there a supported-client matrix maintained per release?
- When will the Tool start talking to the EDZ Library backend?

---

## Files inspected

`src/Oumijia.EdzReader/*`, `src/Oumijia.EplanUi/*`, `src/Oumijia.EplanAddIn/*`, all `*.csproj`, `tools/pack.ps1`, `tools/pack-2022.ps1`, `tools/install-all/EplanTargets.ps1`, `tools/install-all/Install-Tool-Oumijia.ps1`, `docs/BUILD.md`, `docs/RELEASING.md`, `CHANGELOG.md`, repository tags and the full tree content search (excluding `.git`, `bin`, `obj`).

No source file was modified.
