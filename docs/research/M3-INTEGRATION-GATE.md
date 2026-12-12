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

## 6. Current state

**NOT RUN / NOT READY for M3.** The M2 harness does not reference EPLAN assemblies and cannot establish add-in native-DLL resolution or lifecycle behavior. The host EPLAN runtime's own SQLite 1.0.94/SQLite 3.8.6 is not a usable provider (no FTS5) and must not be adopted merely because it is present.
