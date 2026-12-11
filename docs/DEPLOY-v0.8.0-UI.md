# v0.8.0 candidate — implementation and deployment

Baseline: released v0.7.3 commit 8e7eb8f. UI-only feature branch. Never replace stable until owner accepts.

Implemented: shared two-column layout, per-user Light/Dark preference, property table unchanged,
large image and right vertical thumbnails, image zoom, asynchronous bounded preview, exact
EDZ package/XML/picture matching, local ARTICLE_PICTUREFILE via PathMap, export controls regrouped,
log captions. Same UI code shared by both editions. No changes to import/export API handlers.

Limitations: PNG/JPEG/BMP only. EDZ preview skips archives over 512 MiB, image files >12 MiB,
>12M pixels, max 8 images; these limits affect preview only, not EDZ transfer. UNC/removable
network paths and reparse paths not followed for database images. A schematic can be shown if a
matching raster picture is present in the EDZ; proprietary EMA macro rendering is NOT implemented.
Official DrawingService needs project context and version-specific UAT; do not reconstruct macros.
Do not claim full image support. Full EPLAN runtime not tested by Coordinator.

On Windows VM with 2022.0.3 installed, close EPLAN normally, snapshot/backup, then build:
```powershell
dotnet build tests/EdzUiSmoke/EdzUiSmoke.csproj -c Release
& .\tests\EdzUiSmoke\bin\Release\net48\EdzUiSmoke.exe
dotnet build src/Oumijia.EplanAddIn/Oumijia.EplanAddIn.csproj -c Release -p:EplanApiDir="C:\Program Files\EPLAN\Platform\2022.0.3\Bin" -p:EplanApi2022=true
.\installer\Build-Release-Msi.ps1
```
Use WiX 5.0.2 with UI extension per existing build docs. Check exit codes, build manifest and SHA.
Install only on backed-up test VM, preserve v0.7.3 installer and settings for recovery.
Test both themes and forms, selection/checkbox/property parity, no clipping at 100/125/150% DPI,
missing and actual image, rapid selection, memory/disposal, record and per-part export options,
EDZ import/export on confirmed TEST DB, upgrade and rollback. Report failures to coordinator;
executor should not redesign or modify feature code without instruction. No vendor DLLs or data
committed, no production DB write, no release or main merge. 2026 runtime remains unverified.
