TOOL OUMIJIA - MSI CANDIDATE (ELECTRIC P8 2022.0.3)

Candidate, pre-release only. Do not use in production.

Run Tool-Oumijia-Setup.msi. No BAT or Start-menu activation step is needed.
The MSI installs a per-user payload and registers the add-in from INSIDE
EPLAN 2022.0.3 (OumijiaRegister2022.cs via W3u ExecuteScript), then verifies
registration and runs the add-in self-test. A failed verification fails the
install; compensation restores the backed-up STATION settings.

Scope and limits:
- Only Electric P8 2022.0.3. Any other or ambiguous target makes the install
  fail clearly. No 2023-2026 support is implied.
- Close all EPLAN/W3u windows before running the MSI; it refuses to proceed
  otherwise and never force-kills EPLAN.
- Registration is per user. Other EPLAN versions and the shared runtime under
  %APPDATA%\Tool Oumijia\Portal are not overwritten.
- Removal unregisters only this 2022 target; shared files and logs are kept.
- Source: feature/wix-msi-installer, v0.7.3 pre-release candidate. Payload DLLs
  are built from source with EPLAN Platform 2022.0.3 API; see
  msi-output/build-manifest.json for versions and SHA-256 hashes.
- WiX 5.0.2, x64, one self-contained MSI, embedded cab.

Logs: %APPDATA%\Tool Oumijia\logs\register-2022.log, addin.log
Settings backup: %LOCALAPPDATA%\Tool Oumijia\backups (SHA256.csv)
