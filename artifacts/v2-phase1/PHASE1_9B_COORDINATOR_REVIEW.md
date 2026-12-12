# PHASE 1.9B — Coordinator Review

**Date:** 2026-12-12  
**Repository:** `wuwenhou/Tool-Oumijia-EPLAN`  
**Reviewed branch:** `agent/phase1-9-dotnet-sqlite-execution`  
**Reviewed commit:** `c56d9c372f25d81b93dd08d1adc451435219f1f2`  
**Base:** `agent/phase1-7-windows-compat-review` @ `e1a7b7aa1bdc9fef58f43ca3e09ba5b9095df2ac`  
**Review branch:** `coord/phase-1-9-windows-review`  
**Review scope:** GitHub diff, execution report, test-run JSON, provider metadata, harness source, host probe and evidence manifests. No local execution of the Windows harness was performed by Coordinator.

## 1. Coordinator verdict

- **PHASE 1.9B handoff: ACCEPTED WITH FOLLOW-UP FINDINGS.**
- **Candidate .NET harness evidence: ACCEPTED within the explicitly stated candidate-only scope.**
- **Actual Tool SQLite provider: BLOCKED / NOT PRESENT IN THE REVIEWED TOOL SOURCE.**
- **Host EPLAN SQLite runtime: confirmed as a separate host dependency, not the Tool provider.**
- **No Tool provider selection is approved.**
- **No Tool source, installer, MSI or EPLAN settings changes are approved by this review.**
- **Direct R2 implementation, Cloudflare resources, production and merge to main remain unauthorized.**

The strongest result is not that the Tool passed SQLite compatibility. It did not have a SQLite reference in the searched Tool source paths. The useful outcome is a set of candidate-provider observations and a clear list of integration gates for a future local-catalog implementation.

## 2. GitHub verification

Compare:
`e1a7b7aa1bdc9fef58f43ca3e09ba5b9095df2ac...c56d9c372f25d81b93dd08d1adc451435219f1f2`

- Status: `ahead`
- Ahead: 1 commit
- Behind: 0
- Changed files: 16, all under `artifacts/v2-phase1/`
- Changed content consists of the execution report, isolated .NET harness projects/source, probe script and test evidence.
- No application source, installer, MSI, EPLAN registration or settings files were changed in this commit.

Coordinator fetched and inspected:
- `PHASE1_9_DOTNET_SQLITE_EXECUTION_REPORT.md`
- `dotnet-harness/DotnetSqliteHarness/Program.cs`
- `dotnet-harness/FallbackFtsProbe/Program.cs`
- Both project files and host probe script
- `environment.json`, `provider-runtime.json`, `test-run.json`
- Host and fallback FTS logs
- SHA-256 manifests

The final SHA-256 manifest is present and its listed evidence entries agree with the values reproduced in the report. Coordinator has not independently recomputed file SHA-256 from downloaded raw file bytes; the manifest is treated as agent-provided hash evidence.

## 3. Findings accepted

### 3.1 Tool source has no identified SQLite dependency

The report records zero SQLite references in the searched Tool paths (`src/`, `tools/`, `tests/`, `installer/`; C#, project, config and PowerShell files). Thus there is no current Tool SQLite provider to test or identify. This is correctly reported as BLOCKED rather than inferring a provider from EPLAN or a candidate harness.

This does not prove that the Tool contains no database technology of any kind; it establishes that no SQLite provider reference was found within the stated search scope.

### 3.2 Host EPLAN runtime is distinct from the Tool

The read-only host probe reports:
- `System.Data.SQLite 1.0.94.0`
- SQLite native runtime `3.8.6`
- `ENABLE_FTS3` present, `ENABLE_FTS5` absent
- FTS5 and trigram virtual-table creation fail with `no such module: fts5`

This is useful evidence about the host EPLAN runtime only. It must not be treated as the Tool's provider.

### 3.3 Candidate A — System.Data.SQLite.Core 1.0.119

- Target: .NET Framework 4.8, x64 harness
- Native SQLite: 3.46.1
- FTS5 absent from compile options; FTS suite fails at virtual-table creation.
- WAL/checkpoint/concurrency: 7/7 PASS in the candidate harness.
- Open-handle/swap: 5/5 PASS in the candidate harness.

The pooling observation is important: closing the connection was insufficient to release the file lock; `SQLiteConnection.ClearAllPools()` was required before the replacement succeeded. This must be considered in any future provider-specific database swap implementation.

### 3.4 Candidate B — Microsoft.Data.Sqlite 8.0.11

- Native SQLite: 3.41.2
- FTS5 and trigram are present.
- FTS probe: 12 PASS / 1 FAIL.
- F-03 demonstrates that `unicode61 remove_diacritics 2` does not fold Vietnamese `đ/Đ` to `d`.

This is a real search-normalization requirement to address in the future client design. The canonical EPLAN part key must remain unchanged; the extra normalized search representation must be separate.

### 3.5 Process-kill evidence

The candidate harness records:
- CR-08 transaction-before-COMMIT recovery: PASS.
- CR-12a verified `.part` recovery/promotion model: PASS.
- CR-12b corrupt `.part` rejection model: PASS.
- CR-10 FTS rebuild: SKIP because Candidate A has no FTS5.
- CR-01..CR-07 and CR-09: SKIP because no catalog sync/snapshot activation implementation exists.

The report correctly does not present skipped tests as passed and does not claim that the Tool itself was exercised.

## 4. Coordinator follow-up findings

These do not invalidate the handoff, but the following evidence must be tightened before being used as an implementation acceptance gate.

### F1 — F-13 does not yet test an actual normalization function

The Candidate B probe inserts the already-normalized literal `dong co bien tan` into a second FTS table. This proves that the normalized representation is searchable; it does not test a production-quality function that transforms source text and query text from `Đ/đ` to `D/d`.

**Required follow-up:** implement a test-only normalization function and verify both indexed text and query text, including uppercase/lowercase `Đ/đ`, Vietnamese vowel diacritics, NFC/NFD input and idempotence. Keep exact `part_key` untouched.

### F2 — F-11 does not prove parameterized query safety

The operator-like FTS text is embedded as a fixed quoted SQL literal in the test harness. The test does not exercise the application's parameter-binding path or prove that user input cannot alter SQL structure.

**Required follow-up:** add a harness case that uses provider parameters for FTS MATCH input and adversarial strings. Assert the query cannot alter SQL structure or execute a second statement. Clearly separate SQL parameterization from FTS query-language escaping.

### F3 — Foreign-key enforcement is not verified and defaults OFF

The committed `provider-runtime.json` records `foreign_keys: 0` for Candidate A's initial connection. The test plan requires foreign-key enforcement on every relevant connection, but the harness does not include positive/negative FK enforcement tests or verify initialization on pooled/reopened connections.

**Required follow-up:** verify the provider's configured per-connection FK behavior. Test that a valid FK insert succeeds and an invalid FK insert is rejected on a fresh connection, after pool reuse and after reopening. If enforcement requires connection initialization, document the exact provider connection option/initialization contract.

### F4 — CR-11 does not prove the process was killed during an active checkpoint

The harness child writes its marker immediately before calling `PRAGMA wal_checkpoint(TRUNCATE)`; the parent waits for the marker, sleeps a fixed 50 ms, then kills the child. This timing does not establish that checkpoint execution was still in progress at the instant of termination. A fast checkpoint may have completed before the kill.

**Required follow-up:** either redesign the fault injection so an independently observable condition proves the checkpoint is in flight when the kill occurs, or downgrade CR-11 to NOT PROVEN/SKIP and state that only post-checkpoint database integrity was tested. Do not retain the claim “killed during checkpoint” without deterministic evidence.

### F5 — Candidate provider results are not Tool compatibility

All WAL/swap/transaction/download recovery evidence comes from isolated candidate harnesses. They are not evidence for an integrated Tool provider, application connection lifecycle, snapshot implementation or real download pipeline.

**Required follow-up:** preserve candidate-only labels in all future summaries. A provider becomes a Tool provider only after a separately authorized implementation decision and integration tests against the actual Tool build.

## 5. Evidence scorecard

| Area | Coordinator disposition |
|---|---|
| Tool SQLite provider identification | BLOCKED — none found in reviewed source scope |
| Host EPLAN SQLite runtime probe | ACCEPTED as host-only evidence |
| Candidate A FTS5 | FAIL — missing FTS5 compile capability |
| Candidate B FTS5/trigram | ACCEPTED WITH LIMITATION — F-03 fail; F-13 normalization-function gap |
| Candidate A WAL/checkpoint | ACCEPTED as candidate harness evidence; FK gate missing |
| Candidate A file swap/pooling | ACCEPTED as candidate harness evidence |
| CR-08 | ACCEPTED as candidate harness transaction recovery evidence |
| CR-11 | NOT PROVEN as an in-flight checkpoint kill |
| CR-12a / CR-12b | ACCEPTED as synthetic recovery-model evidence, not application pipeline proof |
| CR-01..CR-07 / CR-09 | SKIP/BLOCKED |
| Tool implementation / packaging / MSI | NOT TESTED; no changes authorized |

## 6. Required next step

Create a narrow evidence follow-up branch from commit `c56d9c372f25d81b93dd08d1adc451435219f1f2`:

`agent/phase1-9b-evidence-followup`

Address F1-F4 in §4 using test-only harness changes and new evidence. Do not modify Tool source or production code. For CR-11, a defensible NOT PROVEN/SKIP result is preferable to an unreliable PASS.

After the follow-up, preserve the original Phase 1.9B branch/commit and publish the new evidence branch with a report listing the exact tests added, results and SHA-256 manifest.

## 7. Hold points

- No SQLite provider is selected for the Tool.
- No local catalog implementation is authorized by this review.
- No direct-R2 production implementation until the Backend API DTO is frozen and separately accepted.
- No Cloudflare D1/R2/Workers resources, production migrations, secrets or live Telegram activity.
- No installer/MSI/EPLAN registration/settings changes.
- No merge to main.

**Coordinator disposition:** Phase 1.9B handoff accepted with follow-up findings F1-F4. Candidate test results are useful engineering evidence only; actual Tool SQLite compatibility remains unverified because the Tool currently has no SQLite provider reference in the reviewed source scope.
