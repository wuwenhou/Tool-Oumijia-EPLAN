# M3 HTTP Snapshot Transport — Windows Candidate

**Status: IMPLEMENTED IN THE ISOLATED CATALOG CLIENT / LOOPBACK-MOCK TESTED / WIRE CONTRACT NOT FROZEN.**

This candidate fills a concrete Windows library gap: before this change, \`ISnapshotTransport\` existed only as an interface and the snapshot bootstrap tests used a test-only in-memory transport. The isolated library now has \`HttpSnapshotTransport\` and \`SnapshotBootstrapper.ApplyLatest(...)\`.

This does not wire the library into Tool runtime, implement a Cloudflare route, or authorize any customer API route.

## Candidate transport contract

Every Worker API response uses the mandatory versioned envelope:

\`\`\`json
{ "api_version": 1, "request_id": "<opaque>", "data": {}, "error": null }
\`\`\`

### 1. Fetch the latest immutable manifest

\`GET /api/v1/catalog/snapshot/latest\`

Headers:
- \`Authorization: Bearer <session_token>\`
- \`X-OUMIJIA-Catalog-Client-Version: MAJOR.MINOR.PATCH.BUILD\`

Candidate envelope \`data\`:

\`\`\`json
{
  "manifest_bytes_base64": "<base64 of the exact canonical manifest bytes>",
  "manifest_sha256": "<lowercase SHA-256 of those exact bytes>"
}
\`\`\`

The transport decodes the bytes and verifies SHA-256 before calling the strict schema-v3 manifest parser. The digest must be supplied by the authenticated API out-of-band from the manifest bytes; the client never trusts a hash calculated from its own response after parsing.

### 2. Resolve an opaque shard reference

\`GET /api/v1/catalog/snapshot/shards/{payload_ref}\`

Same bearer and catalog-client-version headers.

Candidate envelope \`data\`:

\`\`\`json
{
  "url": "https://<allow-listed-storage-host>/<short-lived-object-url>",
  "url_expires_at": "2026-12-14T00:00:00Z",
  "sha256": "<same lowercase hash as the manifest shard>",
  "size_bytes": 12345,
  "required_headers": {}
}
\`\`\`

The transport verifies the returned SHA and byte count against the authenticated manifest, requires a future URL expiry, validates HTTPS and the exact storage host allow-list, and blocks redirects. Only the returned required headers are sent to the object URL; the API bearer token is never forwarded to storage.

The transport then streams the binary object body. The bootstrapper independently verifies exact payload length and SHA, the ZIP member name/method/count, the contained SQLite integrity and row count, shard-range uniqueness, and final manifest totals before atomic swap.

## Implementation

- \`src/Oumijia.CatalogClient/HttpSnapshotTransport.cs\`
  - authenticated API envelope parsing;
  - base64 exact-byte manifest transport + trusted SHA;
  - opaque \`payload_ref\` resolution;
  - URL expiry, HTTPS/host allow-list and redirect protections;
  - response-owned stream lifetime management.
- \`SnapshotBootstrapper.ApplyLatest(...)\`
  - obtains the exact manifest bytes and trusted digest from \`ITrustedSnapshotTransport\`;
  - runs the existing strict parser;
  - delegates to the existing atomic snapshot bootstrapper.
- Existing isolated WorkerClient activation/download flow remains unchanged.

## Loopback mock evidence

The test-only mock now exposes candidate endpoints and a local snapshot-object URL. The Windows net48 harness exercises the real \`HttpSnapshotTransport\` implementation through HTTP loopback, not the old in-memory transport, for the end-to-end workflow.

The test flow covers:
1. authenticated manifest retrieval and catalog-client-version header;
2. manifest exact-byte digest verification;
3. authenticated opaque payload-ref resolution;
4. shard URL host allow-list and binary fetch;
5. local SQLite installation and product search;
6. License Key activation through a fake Worker;
7. version-based download authorization and synthetic EDZ size/SHA verification.

It also covers fail-closed paths for a mismatched trusted manifest digest, invalid session token and an out-of-allow-list storage host.

Additional storage security checks in the latest harness verify that:
- the session bearer token is never forwarded to the storage-object request;
- the exact `required_headers` returned by the resolver are sent to storage;
- a storage HTTP redirect is not followed, and the redirect target receives no request.

Windows Actions run [49213099851](https://github.com/wuwenhou/Tool-Oumijia-EPLAN/actions/runs/49213099851) passed **131/131 PASS, 0 FAIL, 0 SKIP** on .NET Framework 4.8 x64. The new E2E-06 checks redirect rejection; E2E-01 also asserts bearer isolation and required-header delivery.

## Contract reconciliation required

The Backend API DTO §8 currently describes snapshot metadata fields directly under the manifest endpoint and shard retrieval by \`snapshot_id + shard_number\`. The Cloudflare wire-manifest candidate instead uses exact canonical manifest bytes, an out-of-band digest, and opaque \`payload_ref\` values.

This Windows transport proposal deliberately follows the latter shape because it preserves exact bytes and keeps storage object keys private. Backend and Cloudflare must explicitly ACCEPT / CHANGE REQUIRED and reconcile:
- whether the manifest response carries exact bytes as base64 or another byte-preserving representation;
- the trusted digest source/binding;
- whether shard resolution is by opaque \`payload_ref\` or by snapshot ID + number;
- required URL headers and expiry semantics;
- the catalog-client-version and session-token requirements.

Until that review is complete, these endpoints are a candidate contract only. The Worker routes remain disabled/fail-closed and no D1/R2 or deployment operation is requested.
