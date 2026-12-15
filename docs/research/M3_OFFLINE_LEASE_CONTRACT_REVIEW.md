# M3 Offline Lease v2 — Windows Contract Review (AGENT-01)

- **Backend candidate reviewed:** `wuwenhou/oumijia-edz-python@32ac1b3797c16f874da6254e72e31979aced68a7`
- **Inputs:** `M3_LICENSE_SERVER_PROTOCOL.md` §14/§14.1, `contracts/offline_lease_v2_golden.json`, `contracts/revocation_event_v1_golden.json`.
- **Golden SHA-256 (exact backend bytes, extracted with `git show`):**
  - `offline_lease_v2_golden.json`: `3483747726aac5787b6f1a07186279944d81309e7867bda0386225a8b9fd6ce1`
  - `revocation_event_v1_golden.json`: `225ed6f2ee5933182daa6ed16d79a3d6033e75df65089d1a238f553b11563ade`
- **Rule followed:** no protocol or golden vector was changed by Windows.
- **Legend:** ACCEPT = Windows can implement as written. CHANGE REQUIRED = the contract needs an owner/author clarification before Windows can implement the complete security property.

## 1. Verdict summary

| # | Item | Verdict |
|---|---|---|
| 1 | Lease v2 claims and canonical signature bytes | **ACCEPT** (with verifier clarifications) |
| 2 | Ed25519 public-key verification | **ACCEPT** |
| 3 | `X-OUMIJIA-Offline-Lease` | **ACCEPT** |
| 4 | Device proof headers and message bytes | **CHANGE REQUIRED** |
| 5 | Freshness ±120 s and stable nonce | **ACCEPT** (clarifications) |
| 6 | Device identity, key enrolment, rebind, revocation | **CHANGE REQUIRED** |
| 7 | `download_id` stable on retry/resume | **ACCEPT** |
| 8 | Local quota is UI/cache; Worker/D1 is authority | **ACCEPT** |
| 9 | Ubuntu unavailable vs Worker/R2/Internet unavailable | **CHANGE REQUIRED** |
| 10 | Lease max 72 h and reconciliation every 12 h | **ACCEPT** (clarifications) |
| + | Revocation `event_id` excludes `sequence` | **CHANGE REQUIRED (additional finding)** |

## 2. Item detail

### 1. Lease v2 claims and canonical signature bytes — ACCEPT

- The signature input is exactly the ASCII bytes `oumj-lease1.<payloadSegment>`; the golden `signing_input_ascii` confirms it. The verifier must use the received segment bytes and must not decode/re-serialize the JSON before verifying.
- The golden payload is canonical JSON with sorted keys and no whitespace. Windows treats this as an encoding rule for producers; the verifier only needs exact segment bytes.
- Required claims: `v=2`, `typ=offline-lease`, `iss=oumijia-license-server`, `aud=oumijia-catalog`, `kid`, `sub`, `dev`, `plan`, period bounds/index, `grant_id`, `lease_id`, `credits_granted>0`, `iat`, `exp`.
- Clarifications requested: reject duplicate JSON keys and non-integer numbers; reject unknown `v`; enforce `exp>iat`, `exp<=iat+72h`, `exp<=period_end`, `period_start<=iat<period_end` on the client as defence in depth.

### 2. Ed25519 public-key verification — ACCEPT

- Ed25519 verification with public keys only is correct for Windows. The golden vector uses the RFC 8032 public test key; it must never be configured in production.
- Keys are selected by `kid`; multiple keys must be accepted during rotation overlap, and old keys must remain for at least the lease residual validity (max 72 h).
- Windows must reject non-canonical signatures and small-order public keys per RFC 8032 strict verification (tested with the golden key and mutated inputs).

### 3. `X-OUMIJIA-Offline-Lease` — ACCEPT

- The header carries the lease token for offline download requests.
- Windows requirement: never log the header, never put the lease in a URL/query, strip it on any cross-origin redirect, and send it only to the expected Worker host.

### 4. Device proof headers and message bytes — CHANGE REQUIRED

- **Message bytes: ACCEPT.** `oumj-device-proof1\ngrant_id\ndownload_id\nnonce\ntimestamp`, UTF-8, LF separators, no trailing LF, decimal Unix seconds. Windows implements exactly this and asserts the bytes.
- **CHANGE REQUIRED:** the contract does not specify the HTTP header names, the signature encoding, the device key identifier, the nonce format/length, or the timestamp unit header. Windows implemented this proposal:
  - `X-OUMIJIA-Device-Proof` = Base64URL (no padding) Ed25519 signature
  - `X-OUMIJIA-Device-Nonce`
  - `X-OUMIJIA-Device-Timestamp` = decimal seconds
  - `X-OUMIJIA-Device-Key-Id`
- These names/encodings must be approved by the contract owner; they are not golden vectors.

### 5. Freshness ±120 s and stable nonce — ACCEPT (clarifications)

- Reject `|server_now - timestamp| > 120 s` with a stable error code.
- The nonce is **stable per `download_id`** across retries/resumes, while the timestamp is refreshed per attempt. The server must accept a new timestamp with the same nonce within the window, and reject an exact `(nonce, timestamp)` replay.
- Nonce should be 8..128 characters of `[A-Za-z0-9_-]`; retention must exceed the timestamp window. Windows keeps used `(nonce,timestamp)` pairs for 24 h.

### 6. Device identity, key enrolment, rebind, revocation — CHANGE REQUIRED

- `dev` in the lease is a **device hash**, not the public key. The contract must define how `device_hash` is derived from the enrolled Ed25519 public key, how it changes on key rotation/rebind, and what proves possession at enrolment.
- Enrolment must use the authenticated online session (Windows exposes a single callback seam; no License Key is passed to it).
- **Platform feasibility:** measured on this VM, Windows CNG provides ECDSA P-256 in software (`cng=True`) but no TPM key (`tpm=False`) and no Ed25519 algorithm. The required Ed25519 device key therefore uses a DPAPI-protected fallback on this platform. The contract should explicitly accept the DPAPI fallback or define an algorithm-agile proof.
- Rebind is online-only, owner-controlled, and must not silently transfer lease credits. Revocation events need a `kid` (currently absent) or a designated revocation key.

### 7. `download_id` stable on retry/resume — ACCEPT

- One credit per unique `download_id`. The client generates it once per logical download, persists it with the partial file, and reuses it for retry, resume and signed-URL refresh. It is never derived from the signed URL or attempt number.
- Cross-grant reuse must remain a conflict.

### 8. Local quota is UI/cache; Worker/D1 is authority — ACCEPT

- The local counter can only deny, never grant. Windows requires both a valid lease and server authorization; it never decrements on failure and resets per lease period.
- Displayed remaining credits are advisory; the server reservation is authoritative.

### 9. Ubuntu unavailable vs Worker/R2/Internet unavailable — CHANGE REQUIRED

- The contract does not define distinct customer states. Windows implemented:
  - `WORKER_UNAVAILABLE` (Worker down, Internet up);
  - `R2_UNAVAILABLE` (Worker up, object storage down);
  - `OFFLINE_ONLY` (Internet down; cached search + valid lease);
  - `ACTIVE` with detail `LicenseServerUnavailable` when Ubuntu is down but no online-only operation is needed (downloads use the lease and do not call Ubuntu);
  - `REAUTH_REQUIRED` with detail `LicenseServerUnavailable` when the operation requires Ubuntu (activation, renewal, rebind, commit).
- The contract should adopt or correct this mapping.

### 10. Lease max 72 h and reconciliation every 12 h — ACCEPT (clarifications)

- The client enforces `exp <= iat + 72h` and `exp <= period_end` and rejects longer leases.
- The 12-hour reconciliation is a client cadence, not a server-enforced rule. On failure the client keeps the lease until `exp`, retries, and warns; it never extends the lease locally.
- Clock skew/rollback handling should be specified (use server timestamps for ordering; persist last-seen time and fail closed on large rollback).

### Additional finding: revocation `event_id` excludes `sequence` — CHANGE REQUIRED

`event_id` is `rev_ + hex(SHA-256(canonical JSON of six identity fields))`, and `sequence` is excluded. Therefore two events for the same identity with different sequences have the **same** `event_id`. A client that deduplicates by `event_id` before sequence ordering can treat a lower-sequence event as a duplicate of a pending higher-sequence event.

Recommendation: either (a) require the issuer to never re-issue a different sequence for the same identity, or (b) include `sequence` in the dedupe key while keeping the golden `event_id` rule unchanged. Windows keeps the golden rule and documents this nuance (test V-10 shows equal event IDs for sequence 10 and 11).

## 3. 2026-12-15 backend update ACK (protocol @ `2000735`)

The License Server branch now specifies the previously missing items. Revised verdicts:

- **Item 4 (device proof headers) → ACCEPT.** §14.2 fixes the canonical set: `X-OUMIJIA-Offline-Lease`, `X-OUMIJIA-Device-Proof`, `X-OUMIJIA-Device-Nonce`, `X-OUMIJIA-Device-Timestamp`; signature is unpadded Base64URL; timestamp is canonical ASCII decimal Unix seconds; nonce is stable for retries of one download and consumed once by D1. Windows removed the extra key-id header from the wire (kept locally only).
- **Item 9 (outage semantics) → ACCEPT.** §14.4 now states: Ubuntu unavailable + Worker/D1/R2/Internet available → a not-expired valid grant may continue downloads within remaining credits, reconciliation retried on the 12-hour cadence, revocation not instantaneous; Worker/D1 unavailable → no new reservation, retryable, never fall back to the local counter; R2 unavailable/integrity failure → no bytes, release/expire the uncommitted reservation; customer Internet unavailable → no new remote download, and the Offline Lease does not imply offline access to uncached R2 objects. Windows corrected its offline message accordingly (no download while offline).
- **Item 6 (device identity) → partially ACCEPT.** §14.3 states `device_hash` is an identifier and is **not mathematically derived** from the public key; enrolment binds `(license_id, device_hash, public_key_hex)` only after an online session proves the same license/device, and the Worker never accepts the mapping from a customer request. Still open: whether the DPAPI-protected Ed25519 fallback is accepted (CNG has no Ed25519 on this platform), rebind/rotation policy, and §14.5's revocation `kid` (explicitly "decision required before freeze").
- **New inconsistency to resolve:** an earlier section says on License Server outage downloads "fail closed (no reserve/commit/release; return retryable 503)", while §14.4 says a valid grant may continue downloads during an Ubuntu outage. §14 is declared canonical, but the owner should reconcile the wording.
- The `event_id` excludes `sequence` finding remains unchanged.

## 4. Safety boundary

No protocol or golden vector was modified. No production key, License Key, API, R2 object, Telegram session, customer data or production service was used. Windows implementation is isolated in `Oumijia.OfflineLease` and not referenced by the Tool runtime.
