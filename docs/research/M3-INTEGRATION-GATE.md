# M3 Integration Gate — SQLite Provider and Native DLL Lifecycle in the EPLAN Add-in

- **Status:** NOT RUN. This gate is a requirement for M3; M2 is an EPLAN-free harness only.
- **Scope:** before any production integration of a SQLite provider into `Oumijia.EplanUi` / `Oumijia.EplanAddIn` or the installer.
- **Constraint:** no production csproj, runtime Tool, MSI/installer, EPLAN registration/settings or release change is authorized by this document.

## 1. Provider and native DLL resolution

| ID | Check | Expected |
|---|---|---|
| G-01 | Provider identity in the EPLAN add-in process | exact package/version and native SQLite version match the accepted M2 candidate |
| G-02 | Managed DLL location | `Oumijia.*` and provider managed DLLs load from the add-in/shared runtime folder |
| G-03 | Native `e_sqlite3.dll` resolution | resolved from the same add-in folder after EPLAN's shadow copy; record the exact loaded module path |
| G-04 | No machine-wide install | works on a clean VM with no SQLite in GAC/PATH/registry |
| G-05 | Offline install | after copying the payload, no network access is needed |
| G-06 | Version pinning | provider/native versions are pinned and hashed in the manifest; no dynamic download |
| G-07 | Conflicting native DLL | a wrong/older `e_sqlite3.dll` is detected (version/log) rather than silently loaded |

## 2. x86/x64 loading

| ID | Check | Expected |
|---|---|---|
| G-08 | Process architecture | EPLAN and the add-in are x64 (`Environment.Is64BitProcess=true`) |
| G-09 | Wrong-architecture native DLL | a controlled test with the x86 DLL fails with a clear `BadImageFormatException`/load error, never a silent fallback |
| G-10 | No x86 support claim | documentation states x64 only |

## 3. Initialization and disposal

| ID | Check | Expected |
|---|---|---|
| G-11 | Provider init | `SQLitePCL.Batteries_V2.Init()` (or equivalent) runs once; repeated init is safe |
| G-12 | Capability probe in-process | FTS5, unicode61 and trigram are available in the EPLAN process |
| G-13 | Connection lifecycle | open/search/close repeated 1 000 times; no handle growth, no leaked connections |
| G-14 | Pool disposal | `ClearAllPools()` on add-in shutdown and before any DB swap; file handle released |
| G-15 | DB swap while EPLAN is open | replacement is refused while a connection/handle is open and succeeds after full disposal |
| G-16 | Add-in unload/reload | no unhandled exception, no locked DB, logs closed |
| G-17 | EPLAN restart | catalog reopens, integrity OK |
| G-18 | MSI upgrade/rollback | old and new add-in folders do not leave a locked or mixed native DLL |

## 4. Runtime lifecycle and recovery

| ID | Check | Expected |
|---|---|---|
| G-19 | End-to-end in EPLAN | library open → search → download authorization (mock/loopback) → `.part` verify → import form |
| G-20 | Process kill during delta apply | reopen with committed cursor, no partial batch |
| G-21 | Process kill during snapshot swap | previous or fully validated DB, never partial |
| G-22 | Signed URL handling | no URL/token in logs, history, crash dumps or UI |
| G-23 | Host/redirect policy | only the authorized R2 host over HTTPS; cross-origin redirect aborts |
| G-24 | UI thread | no long DB work on the EPLAN UI thread |

## 5. Exit criteria

- Every ID above has PASS/FAIL/SKIP with raw evidence in the EPLAN add-in process.
- No unhandled exception, no leaked handle, no locked catalog file after shutdown.
- No production data, Telegram session, secret or license data used.
- Production dependency changes remain a separate owner-approved step after this gate passes.

## 6. Current state (M2)

**NOT RUN / NOT READY for M3.** The M2 harness does not reference EPLAN assemblies and cannot establish add-in native-DLL resolution or lifecycle behavior. The host EPLAN runtime's own SQLite 1.0.94/SQLite 3.8.6 is not a usable provider (no FTS5) and must not be adopted merely because it is present.

## 7. M3 execution evidence (2026-12-12)

Executed via EPLAN Scripting (`W3u.exe … ExecuteScript /ScriptFile:…`) inside the real EPLAN Electric P8 2022.0.3 x64 process. The script loaded the candidate provider assemblies from a test folder by reflection and called `SQLitePCL.Batteries_V2.Init()`. No EPLAN registration or settings were changed. Evidence: `artifacts/m3-eplan-probe/eplan-probe.log`.

| Gate | Result | Evidence |
|---|---|---|
| G-01 provider identity in process | **PASS** | `Microsoft.Data.Sqlite 8.0.11`, SQLite `3.41.2` in EPLAN process |
| G-03 native `e_sqlite3.dll` resolution | **PASS** | loaded module path = `…\m3-eplan-probe\e_sqlite3.dll` after `SetDllDirectory` |
| G-08 process architecture | **PASS** | `is64bit_process=True` |
| G-11 provider init | **PASS** | `batteries_init=OK` |
| G-12 FTS5/unicode61/trigram in process | **PASS** | `ENABLE_FTS5`; `unicode_may=1`; `trigram_1AG40=1`; 2-char=0; CJK 3-char=1 |
| G-13 connection lifecycle (basic) | **PASS** | close → `ClearAllPools` → reopen → count OK |
| G-14 pool disposal API | **PASS** | `ClearAllPools` invoked successfully |
| G-09 wrong-architecture DLL | **PASS** | x86 `e_sqlite3.dll` load in x64 EPLAN -> handle null, `error=193 ERROR_BAD_EXE_FORMAT` |
| G-15 DB swap while EPLAN open | **PASS (mechanism)** | `File.Replace` blocked by open .NET connection (`IOException`), succeeds after `ClearAllPools`; integrated catalog swap still NOT RUN |
| G-16 add-in unload/reload | **NOT RUN** | requires add-in lifecycle deployment |
| G-17 EPLAN restart | **PASS (probe)** | two independent W3u runs produce identical PASS results |
| G-18 MSI upgrade/rollback | **NOT RUN** | no MSI change authorized |
| G-19 end-to-end catalog/download in EPLAN | **NOT RUN** | requires frozen API DTO + integration |
| G-20..G-23 process-kill, signed URL, UI thread | **NOT RUN** | covered only by the isolated harness in M2/M3 unit tests |

Conclusion: the provider/native/FTS5/initialization path, wrong-architecture rejection, file-lock swap mechanism and restart repeatability are proven in the EPLAN process. The add-in unload/reload, MSI upgrade/rollback and end-to-end integration gates remain **NOT RUN**, so the Tool integration is **NOT READY** for release.
