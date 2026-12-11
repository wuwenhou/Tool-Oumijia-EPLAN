# OUMIJIA EDZ Library v1 — implementation notes

## Workflow
1. Open Tool Oumijia → Kho EDZ.
2. Search part number, filename, or manufacturer.
3. Select one single-part EDZ artifact from OUMIJIA's split artifact catalog.
4. Choose Tải EDZ or Tải & nhập EPLAN.
5. Download is verified by size and SHA-256; import uses the existing ImportEdzForm.

## Security and architecture
- API implementation is in the separate repository branch \`wuwenhou/oumijia-edz-python:feature/edz-library-api-v1\`.
- Windows API URL and token are user-configured. Token is encrypted with Windows DPAPI (CurrentUser).
- Default URL is \`https://oumijia.auxois-alkaid.ts.net/edz-library\`; the server normalizes the \`/edz-library\` mount prefix.
- The API binds only to loopback. Configure Tailscale Serve separately after staging validation. Never expose a public listener.
- Server reuses the current EDZ Service Telethon client and destination entity; no second Telegram session is created.
- Catalog only exposes artifact rows in state \`posted\`, with non-null target_message and no unverified/unproven validation.
- Download resolves the exact Telegram target_message, checks Telegram document size and SHA-256 before content is available.
- Windows verifies expected size and SHA-256 again. Partial files are retained to resume HTTP Range transfers.
- Import sends the verified local file into the existing ImportEdzForm, preserving current confirmation and Parts Database behaviour. It does not place devices in an open drawing.

## Current limitations
- Search fields are part number, file name and brand only; designation/description/EAN require later catalog enrichment.
- No remote image/macro preview before download.
- No automatic Tailscale Serve changes or token rotation.
- No account-level role system beyond Tailscale access and the bearer token.
- Import target is Parts Database only.

## Acceptance guardrails
Keep MSI 0.8.7 intact. MSI 0.8.9 is a separate registration-hotfix candidate. Kho EDZ uses action ordinal 34; the previous MSI 0.8.7 runtime is verified through the new `VerifyPrevious` operation (six legacy actions), while `Verify` requires all seven candidate actions. MSI 0.8.8 failed and must not be reused. Do not deploy to live production until staging tests pass. Do not publish tokens, production DB files, Telegram sessions, or vendor EDZ files to GitHub.
