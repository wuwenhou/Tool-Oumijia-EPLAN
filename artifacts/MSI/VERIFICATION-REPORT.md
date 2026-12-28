# TASK-MSI-001 — Verification Report

Executor: OpenCode on Windows VM | EPLAN Electric P8 2022.0.3 | WiX 5.0.2 x64 per-user

## Source & artifact
- Branch: feature/wix-msi-installer
- Commit: 2e26d96e66146fd56d48e2189f93f0bef392c03f
- Build: dotnet build net48 x64, EplanApiDir=C:\Program Files\EPLAN\Platform\2022.0.3\Bin, EplanApi2022=true (0 warning / 0 error)
- Payload source: freshly built DLLs + OumijiaRegister2022.cs + OumijiaReadReg.cs + install-all scripts; explicit manifest build-manifest.json with source + SHA256; no old DLLs; no provenance-unknown binaries; no PortalHost/WebView2.
- MSI (this artifact): C:\Users\oumijia\Documents\Default Project\artifacts\MSI\Tool-Oumijia-Setup.msi
- MSI SHA256: 31A93E491EF2858CC1A359E1F487CE967AB3A7EFE98CB883CBE8BA60AD88E6D0
- MSI length: 1785856 bytes
- WiX: wix build -arch x64 -ext WixToolset.UI.wixext -culture en-US; one self-contained embedded-cab MSI; no BAT step; no SYSTEM custom action; registration via in-EPLAN script in user context; per-user; target isolated to Electric P8 2022.0.3.

## Phase 1
- PASS read required docs (AGENTS.md, INSTALL.md, BUILD.md, Install-2022.ps1, OumijiaRegister2022.cs, Build-Release-Msi.ps1)
- PASS identify Variant=Electric P8, Version=2022.0.3, W3u=C:\Program Files\EPLAN\Electric P8\2022.0.3\Bin\W3u.exe, API Platform 2022.0.3, per-user context, no first-W3u selection
- PASS MSI installed state (old 0.5.1 preview), no prior Oumijia registration / no migration conflict (read-back keys absent)
- PASS EPLAN settings read-back from inside EPLAN (OumijiaReadReg.cs)
- PASS compile-check registration scripts (csc + API 2022.0.3)
- PASS backup settings (72 files) + runtime before changes, SHA256.csv; EPLAN closed by owner, not force-killed

## Phase 3 (this VM)
| Test | Result | Evidence |
|---|---|---|
| Clean install (EPLAN closed) | PASS | msiexec /i -> 0; registered + verified; SELFTEST OK; readreg keys present |
| EPLAN restart + real ribbon Tool Oumijia | PASS | GUI screenshot: Quan ly EDZ Nhap EDZ/Xuat EDZ/Menu bar + Eplan Cloud; window Tool Oumijia — Nhap EDZ |
| Registration read-back from inside EPLAN | PASS | OumijiaReadReg.cs log: module + 5 actions -> isolated 2022 runtime |
| Self-test + EDZ/Data Portal actions present | PASS | SELFTEST OK; XMVCCloudSolutionAction/GfDialogManagerShow/MfToggleMainMenuAction found; ribbon groups present |
| EDZ preview on test DB | NOT RUN | no confirmed test Parts Database; refusing to touch Parts Database production |
| EDZ import/export data + native Data Portal login/download | NOT RUN | scope guardrails; would modify DB / needs EPLAN account |
| Repair | PASS | re-run MSI -> 0; registered+verified+SELFTEST; state Finalized |
| Uninstall (correct target only) | PASS | msiexec /x -> 0; UNREGISTERED 2022 only; read-back keys absent; shared runtime kept |
| Reinstall | PASS | reinstall -> 0; state Finalized; verified + SELFTEST |
| Upgrade/downgrade | NOT RUN | MajorUpgrade(schedule afterInstallInitialize, DowngradeErrorMessage) configured; not exercised end-to-end |
| Failure rollback | PARTIAL | registration-level Stage/Rollback + CA rollback (CA_Rollback2022, impersonate user, return ignore) verified; full MSI failure injection not run |
| EPLAN-open blocked safely | PASS | install while EPLAN running -> 1603; "EPLAN/W3u is running"; no force kill; EPLAN responsive |
| Logs + backups preserved | PASS | %APPDATA%\Tool Oumijia\logs\register-2022.log/addin.log/readreg.log + %LOCALAPPDATA%\Tool Oumijia\logs\msi-ca-*.log + backups\pre-2022-* (SHA256.csv); MSI logs |
| No production Parts DB / license bypass / secrets | PASS | EDZ import not run; no license changes; no tokens/secrets in repo/issue |

## Known limitations / not published
- Candidate only; not merged to main; not published stable. Per issue scope; upgrade/downgrade + full MSI rollback injection + EDZ-on-test-DB + native Data Portal runtime remain to be completed where a confirmed test DB / EPLAN account exists.
- No Rittal binaries/branding copied; no offline settings edit; no SYSTEM custom action.
