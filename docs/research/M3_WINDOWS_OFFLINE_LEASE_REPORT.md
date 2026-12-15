# M3 Windows Offline Lease v2 Client — Implementation Report (AGENT-01)

- **Agent:** AGENT-01 (Windows), VMware VM `DESKTOP-SF4TGUV`, Windows 10 IoT Enterprise LTSC 2021 build 19044, x64.
- **Repository:** `wuwenhou/Tool-Oumijia-EPLAN`
- **Branch:** `agent/m3-windows-catalog-client`
- **Base for this work:** branch remote HEAD `e53573ecd345e57471146dd1c5dce30f8957236c` (checked with `git ls-remote` before editing; local worktree fast-forwarded from `7876be8`).
- **Backend candidate:** `wuwenhou/oumijia-edz-python@32ac1b3797c16f874da6254e72e31979aced68a7`.
- **Type:** isolated client module + tests. Not referenced by the Tool runtime; no production csproj, MSI, EPLAN registration/settings, release or main change.
- **Boundary:** no production endpoint, no real License Key, no customer data, no Telegram/Ubuntu/R2/Cloudflare operation.

## 1. Deliverables

| # | Deliverable | Location |
|---|---|---|
| A | Contract review (ACCEPT / CHANGE REQUIRED) | `docs/research/M3_OFFLINE_LEASE_CONTRACT_REVIEW.md` |
| B | Lease v2 verifier (public key only) | `src/Oumijia.OfflineLease/Lease.cs` |
| B | Device identity, DPAPI key store, device proof, nonces, stable download id | `src/Oumijia.OfflineLease/DeviceIdentity.cs` |
| B | Revocation v1 verifier + ordered cache | `src/Oumijia.OfflineLease/Revocation.cs` |
| B | Orchestrator: lease cache, quota UI cache, status matrix, reconciliation | `src/Oumijia.OfflineLease/OfflineLeaseClient.cs` |
| B | Strict JSON, Base64URL, hex, DPAPI state store | `src/Oumijia.OfflineLease/Core.cs` |
| C | Golden-driven tests | `tests/Oumijia.OfflineLease.Tests/Program.cs` |
| C | Golden fixtures (exact backend bytes) | `tests/Oumijia.OfflineLease.Tests/Fixtures/*.json` |

The module is `Oumijia.OfflineLease`, net48/net481, x64, no EPLAN reference. Dependency: `BouncyCastle.Cryptography 2.5.1` (MIT) for Ed25519 verification/signing primitives.

## 2. Contract review summary

Full detail: `M3_OFFLINE_LEASE_CONTRACT_REVIEW.md`. Verdicts: **6 ACCEPT** (items 1,2,3,5,7,8,10), **3 CHANGE REQUIRED** (items 4,6,9) + one additional finding (revocation `event_id` excludes `sequence`). No protocol or golden vector was modified.

## 3. Implementation

### 3.1 Lease v2 verification (public key only)

- Token `oumj-lease1.<payload>.<signature>`; Ed25519 signature verified over the exact ASCII bytes `oumj-lease1.<payloadSegment>`.
- Strict JSON payload parser: duplicate keys, trailing data, non-integer numbers and malformed escapes are rejected.
- Required claim validation: `v=2`, `typ`, `iss`, `aud`, `kid`, `sub`, `dev`, `plan`, period bounds/index, `grant_id`, `lease_id`, `credits_granted>0`, `iat`, `exp`.
- Enforced: `exp>iat`, `exp-iat<=72h`, `exp<=period_end`, `period_start<=iat<period_end`, `iat` not more than 120 s in the future, `now<exp`.
- Optional expected `license_id`/`device_hash` mismatch returns `LicenseMismatch`/`DeviceMismatch`.
- `kid` lookup only in a public-key ring. **No private signing key exists on Windows.**

### 3.2 Device identity and proof

- Device key: Ed25519 keypair generated locally from 32 random bytes; state stored only in a DPAPI CurrentUser file. Public API exposes only `KeyId` and `PublicKeyBase64Url`; the private seed is never returned.
- Platform probe on this VM: CNG ECDSA P-256 software key **available**, TPM key **unavailable**, **CNG has no Ed25519**; the DPAPI-protected Ed25519 fallback is therefore used. No TPM claim is made.
- Enrolment: one authenticated online callback seam (`EnrollDeviceKey(Func<DeviceKeyInfo,bool>)`); it receives only the public key and never a License Key.
- Rotation: new key becomes current; the old public key remains active until its retirement time (>= lease residual validity).
- Device proof message: `oumj-device-proof1\ngrant_id\ndownload_id\nnonce\ntimestamp` (UTF-8, LF, no trailing LF, decimal seconds), signed by the device key. Header proposal: `X-OUMIJIA-Device-Proof`, `-Nonce`, `-Timestamp`, `-Key-Id` (CHANGE REQUIRED in the contract).
- Nonce is stable per `download_id`; timestamp is fresh per attempt; exact `(nonce,timestamp)` replays are recorded for 24 h.

### 3.3 State, quota and status

- Lease cache, local quota cache, nonces, device keys and download ids are DPAPI-protected. **No raw License Key is stored anywhere.**
- `download_id` is generated once per logical download (key = version + destination) and reused across retry/resume/URL refresh.
- Local quota is UI/cache only: `CanStartDownload` requires both a valid lease and server authorization and can only deny. Duplicate completion does not double count.
- Status matrix: `ACTIVE`, `LIMIT_REACHED`, `LEASE_EXPIRED`, `REAUTH_REQUIRED`, `WORKER_UNAVAILABLE`, `SUSPENDED`, `REVOKED`, plus `R2_UNAVAILABLE` and `OFFLINE_ONLY` to keep the four outage causes distinct. `OutageDetail` records `LicenseServerUnavailable`, `WorkerUnavailable`, `R2Unavailable`, `InternetUnavailable`.
- Revocation: received events are verified (event id recomputed, Ed25519 signature), then applied in strictly increasing sequence order; gaps are pending, duplicates ACKed, conflicts rejected. An un-received revocation leaves residual lease validity until `exp` (max 72 h); instant revocation is not claimed.
- Reconciliation: due every 12 h; a failed reconciliation does not advance the checkpoint.

## 4. Test results

```powershell
dotnet build tests/Oumijia.OfflineLease.Tests/Oumijia.OfflineLease.Tests.csproj -c Release
tests/Oumijia.OfflineLease.Tests/bin/Release/net48/Oumijia.OfflineLease.Tests.exe
```

**Result: `TOTAL=69 PASS=69 FAIL=0`** (exit 0). Log: `artifacts/m3-offline-lease-evidence/tests.log`.

| Group | Checks | Result |
|---|---:|---|
| A. Lease v2 (golden, tampered payload/signature, expired, not-yet-valid, license/device mismatch, 72h, period, malformed/padded, unknown kid, duplicate key, float claim) | 15 | PASS |
| B. Revocation v1 (golden, recomputed id, tampered id/field, apply/duplicate, gap/drain, sequence-excluded-from-id) | 10 | PASS |
| C. Device identity/proof (exact bytes, LF count, verify/tamper, freshness ±120s, nonce, replay, DPAPI persistence, no private API, rotation/retire, new-key proof, platform probe) | 18 | PASS |
| D. Download id/quota/status (stable id persistence, local gate never grants, limit, worker/internet/R2/Ubuntu distinctions, no-lease, expired, pending revocation, revoked, enrolment) | 22 | PASS |
| E. Reconciliation (initial due, 12h, failure does not advance) | 4 | PASS |

Builds: `Oumijia.OfflineLease` net48 **PASS** (and net481 target is supported by the csproj), tests net48 **PASS**, 0 warning / 0 error. No EPLAN API is required for this module.

## 5. CI

The repository has Windows PowerShell CI workflows, but they do not include `Oumijia.OfflineLease.Tests`. No Windows CI job was run for this branch; the results above are from the VMware VM. Adding the project to CI is a follow-up and is not claimed as PASS.

## 6. Limitations / NOT READY

- No real Worker, License Server or R2 endpoint; no HTTPS integration.
- No production Tool integration; the module is isolated.
- Device-key CNG/TPM Ed25519 is not available on this platform; DPAPI fallback only.
- Header names/encoding, nonce policy, revocation `kid`, device-hash derivation and outage-state mapping need contract-owner approval.
- Rebind, quota windows, License Key storage/re-entry and offline grace remain owner decisions (IA-01/02/04/05/11).
- No Windows CI execution.

## 7. Delivery record

- Base branch HEAD before editing: `e53573ecd345e57471146dd1c5dce30f8957236c`.
- Local implementation commit: branch tip (SHA reported in the task response; not pushed).
- **Push status: BLOCKED** on 2026-12-15. GitHub returned
  `403 "Sorry. Your account was suspended"` for account `huyenlongxz3132003-crypto`
  (both `git push` and `gh` API). The remote branch HEAD therefore remains
  `e53573ecd345e57471146dd1c5dce30f8957236c` (last successful `git ls-remote`),
  and the Issue #9 / Backend Issue #7 updates could not be posted.
- SHA-256 manifest of changed files: `artifacts/M3-OFFLINE-LEASE-SHA256-MANIFEST.txt`.

## 8. Tóm tắt tiếng Việt

Đã triển khai module độc lập `Oumijia.OfflineLease`: verify Lease v2 chỉ bằng public key Ed25519, strict JSON, giới hạn 72 giờ và period; device key Ed25519 lưu bằng DPAPI (CNG/TPM không hỗ trợ Ed25519 trên máy này), enrol qua callback online, rotate có giữ key cũ; device proof đúng UTF-8/LF/timestamp thập phân với nonce ổn định theo `download_id`; cache lease/quota/nonce DPAPI, không lưu License Key; `download_id` ổn định khi retry/resume; quota cục bộ chỉ có thể từ chối chứ không cấp quyền; phân biệt Ubuntu/Worker/R2/Internet outage; revocation có thứ tự và residual validity tối đa 72 giờ. Test **69/69 PASS**. Contract review: 6 ACCEPT, 3 CHANGE REQUIRED (header/encoding device proof; device identity/enrolment/rebind/revocation; outage states) + event_id loại trừ sequence. Chưa có real endpoint, chưa tích hợp Tool runtime, chưa có Windows CI.
