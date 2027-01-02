# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.8.0.9] - 2027-01-02 — "Đồng bộ danh mục cục bộ + giới hạn tải 10 file"

### Added
- Worker v0.3.3: `GET /api/v1/catalog` (xác thực bằng session) trả metadata toàn bộ danh mục theo trang bằng cursor, lọc được theo `q`, `part_key`, `filename`, `brand`, `availability`. Endpoint chỉ đọc — không ghi demand, không trả bytes.
- Thư viện EDZ: khi kết nối thành công, Tool đồng bộ toàn bộ danh mục metadata về lưu cục bộ trên máy khách (`%APPDATA%\Tool Oumijia\library-api`); `Tìm kiếm` ưu tiên tìm trong danh mục cục bộ, không thấy mới tra trực tiếp trên server. Đồng bộ dở dang không phá danh mục cục bộ cũ.

### Changed
- `Tải & nhập EDZ` chỉ tải tối đa **10 file mỗi lần bấm**; chọn quá 10 sẽ bị chặn và báo rõ. File chỉ được tải từ server/R2 khi người dùng bấm tải các part đã tick.

### Verified
- Build Add-in `net48` / API 2022.0.3: **0 warning / 0 error**; `AssemblyVersion`/`FileVersion` 0.8.0.9. `tests/EdzUiSmoke` PASS; integration harness **64/64 PASS** (gồm kiểm tra client `CatalogAsync` phân trang/tìm kiếm); Worker e2e **155/155 PASS**.
- Deploy Worker v0.3.3 production (version `b6df3f07-1852-414c-889f-6ee1297a6f69`); smoke catalog bằng session test PASS (phân trang, tìm đúng part, `demand_pending` không đổi).
- Deploy DLL vào `%APPDATA%\Tool Oumijia\AddIn`; backup bản trước tại `E:\Opencode\backups\tool-oumijia-dll-20270102-122857\`. Hash DLL đã deploy:
  - `Oumijia.EplAddin.EDZ.dll` (27.648 B): `3d2705db4a98c8c0c5611c16c149198713d15b7516de32fb5d94241bea265f01`
  - `Oumijia.EplanUi.dll` (197.120 B): `eaba359de46b0bcffd3c18d63aaf10edfc07e1a26023c16d35855f3c7afbffab`
  - `Oumijia.EdzReader.dll` (35.328 B): `66f4899e6efb81ef081aaffa5cce27281fe5b5c77435b0069a5e1d780ccb0ac0`
  - `SharpCompress.dll` (2.475.008 B): `c58e933e2203a097c54cbe8cd5d6b5523c214c3d0b3b689ec43db0fafa169704`

## [0.8.0.8] - 2026-12-28 — "Redesign dark-only + Kho EDZ (Thư viện EDZ) + sửa 3 lỗi C3"

Bản pre-release, chưa phải bản ổn định. QA retest đợt 2 chưa chạy; chưa mở lại EPLAN GUI thật sau redesign; nhập thật vào Parts Database vẫn chờ Owner chỉ định DB thử nghiệm.

### Added
- **Kho EDZ → `Thư viện EDZ`** (Add-in, action `OumijiaEdzLibrary`, ordinal 34): tra cứu part qua Worker v0.3.1 (`GET /api/v1/edz/lookup?name=`), kết quả + chi tiết bên phải (`Danh sách Part`); cột trái là danh sách part chờ tải có checkbox.
- **`Cấu hình`** (hộp thoại 680×340): nhập `Worker URL` + `License key` (`OUM-XXXX-XXXX-XXXX-XXXX`), nút `Kiểm tra` / `Lưu`. Tool chỉ lưu `Worker URL` + session token (DPAPI `CurrentUser`), **không lưu License key**; session có hiệu lực 30 ngày.
- **`Yêu cầu tải`**: gọi lại lookup (ghi demand nếu part `pending`) rồi thêm part vào cột trái. **`Tải & nhập EDZ`** chỉ tải các part đã tick qua signed URL R2 ngắn hạn (30–300 giây, mặc định 300), xác minh kích thước + SHA-256 rồi mở `ImportEdzForm`.
- **`Nhật ký`** mở cửa sổ log đầy đủ; footer chỉ giữ 1 dòng log mới nhất + nút chính (`EdzFooterBar`).
- **`Cách xuất`**: hộp thoại riêng (`FitToContent`; ~840×310 cho cây / ~840×400 cho theo loại bản ghi) gom phạm vi, loại bản ghi, đóng gói, thư mục đích; nút `Xong`.
- Dark title bar native qua DWM; màu/font tập trung tại `EdzDialogStyle` + `EdzTheme`; property list owner-draw; tabs `Thuộc tính` / `Xem trước` (`EdzPreviewPanel`).

### Changed
- **Redesign dark-only** theo 4 mockup đã duyệt: `Thư viện EDZ`, `Nhập EDZ`, `Xuất EDZ`, `Cách xuất`; bỏ nút chuyển Sáng/Tối.
- Kích thước: client mặc định ~1234×690, tối thiểu 1040×640.
- Toolbar `Nhập EDZ`: `Thêm tệp` / `Chọn hết` / `Bỏ chọn` / `Nhật ký`; footer `Đã nạp: {gói} gói | Chọn: {part}/{tổng} part | Lỗi: {lỗi}` + nút `Nhập EDZ`.
- Toolbar `Xuất EDZ`: `Chọn hết` / `Bỏ chọn` / `Nhật ký` / `Cách xuất`; toolbar `Thư viện EDZ`: `Cấu hình` / `Yêu cầu tải` / `Nhật ký`.
- Bỏ khỏi giao diện: `Thêm thư mục`, `Xóa gói chọn`, `Xóa hết`, `Lấy từ Parts Management`, `Chỉ tải EDZ` và khối chọn thư mục ở đáy form.
- Giữ nguyên logic EPLAN/EDZ, preview ảnh/sơ đồ và API nhập/xuất.

### Fixed
- C3 #1: nút `Cấu hình` luôn mở hộp thoại cấu hình (`ConfigureAsync`).
- C3 #2: `ConnectAsync` gọi `ValidateSessionAsync()` (lookup tên rỗng trả `400 invalid_name`, phân biệt session hợp lệ với `401`); lỗi `401` reset `_client` và thêm gợi ý "Bấm Cấu hình để nhập License key mới."; `DescribeConnectionError` không lặp prefix.
- C3 #3: tắt autocomplete của ô tìm kiếm một cách tường minh (`AutoCompleteMode.None`, `AutoCompleteSource.None`); chưa tái hiện được nguyên nhân gốc, chờ QA retest đợt 2.

### Verified
- Build Add-in `net48` / API 2022.0.3: **0 warning / 0 error**; `AssemblyVersion`/`FileVersion` 0.8.0.8.
- `tests/EdzUiSmoke`: **PASS**; integration harness `oumijia-cloudflare` (`tests/integration/run.mjs`): **64/64 PASS** (C# flow 27 check, UI 17 check, Worker/admin/Sync Agent).
- Render offscreen 11 ảnh (`Thư viện EDZ`, `Cấu hình`, `Nhập EDZ`, `Xuất EDZ`, `Cách xuất`): khớp mockup về kích thước, đường kẻ, divider, giá trị cột; **chưa phải GUI EPLAN thật**.
- Deploy DLL 28/12 vào `%APPDATA%\Tool Oumijia\AddIn`; backup bản 27/12 tại `E:\Opencode\backups\tool-oumijia-dll-20261228-095109\`; `Install-AddIn.ps1` xác nhận `Version=0.8.0.8`.
- Hash DLL đã deploy:
  - `Oumijia.EplAddin.EDZ.dll` (27.648 B): `a75845e620e5a3b034b82b4083a5d60973ce708ed8da5b0c194922863d9f283d`
  - `Oumijia.EplanUi.dll` (184.320 B): `e577c2bbc2947faff59510e35defad88ea742138d2595611b5c75ab0b98f3503`
  - `Oumijia.EdzReader.dll` (35.328 B): `833235a70c05e7e250f7afcced14bc0e78ca3bc4d3dd7803be5d985a1291e4d9`
  - `SharpCompress.dll` (2.475.008 B): `c58e933e2203a097c54cbe8cd5d6b5523c214c3d0b3b689ec43db0fafa169704`

### Known issues / chưa xác minh
- Chưa mở lại EPLAN GUI thật sau redesign dark-only.
- Nhập thật vào Parts Database (B4) vẫn **BLOCKED** cho tới khi Owner chỉ định Parts Database thử nghiệm và QA xác nhận.
- QA đợt 2 chưa chạy; Script Edition `0.8.0-script.1` chưa UAT lại trên EPLAN Education 2026.0.3.
- MSI: giữ nguyên MSI 0.8.7; `installer/Build-Release-Msi.ps1` hiện là candidate MSI 0.8.9 (registration hotfix, Tool 0.8.0 / assembly 0.8.0.8); MSI 0.8.8 failed — không tái sử dụng.

## [0.8.0.6] - 2026-12 — "Schematic selector & diagnostics (MSI 0.8.7)"

### Added
- Selector sơ đồ cố định ở đầu panel preview, không cuộn theo thumbnails; hai host ảnh/sơ đồ loại trừ nhau; chuyển view ngay trước khi render; toolbar wrap ở chiều hẹp.
- Chẩn đoán: `%LOCALAPPDATA%\Tool Oumijia\logs\schematic-preview.log` (cục bộ, có giới hạn) + journal ghi stage, part/macro thực tế, load, project, display-list, paint, exception.

### Changed
- Smoke test hosted WinForms dùng Label tổng hợp để kiểm tra click/chuyển view, raster completion, chuyển ảnh, disposal — **không phải bằng chứng native rendering**.

### Notes
- Báo cáo trên 0.8.6: selector không đổi view với part SEW.MC07B0015-5A3-4-00 dù đã mở `ESS_Sample_Macros`; nguyên nhân gốc chưa được chứng minh.
- `paint.ok` chỉ xác nhận API trả về, chưa xác nhận symbol hiển thị đúng; native `DrawingService`/EMA/EMS vẫn chưa được kiểm chứng.

## [0.8.0.5] - 2026-12 — "Minimal UI (MSI 0.8.6)"

### Changed
- Cả hai form EDZ: bảng màu neutral light + charcoal dark, nút dịu hơn, accent xanh cho hành động chính/selection, tab phẳng hơn, giảm spacing và thu gọn vùng journal.
- Import journal 190→148 logical px; export footer 332→272 / 410→350; vùng preview chính cao hơn. Giữ nguyên toàn bộ control/handler; toolbar sơ đồ vẫn đủ representation, variant, view, fit, zoom; canvas trắng giữ màu sơ đồ.

### Notes
- Native title bar/scrollbar và layout DPI 125/150% vẫn chưa được xác minh trên VM.

## [0.8.0.4] - 2026-12 — "Xem trước sơ đồ bằng DrawingService (MSI 0.8.5)"

### Added
- `Sơ đồ điện` trong selector bên phải của cả hai form: EPLAN `DrawingService` vẽ macro thật vào vùng preview lớn; `MultiLine` / `SingleLine` / `Overview`, biến thể 1–16 (zero-based index), fit + zoom; mặc định MultiLine A.
- Export: macro lấy từ `ARTICLE_GROUPSYMBOLMACRO` + `PathMap`; import: chỉ dùng đúng package, XML và macro manifest path của part đang chọn, giải nén đúng macro đó vào thư mục tạm và xoá khi dispose. Không fallback theo basename, không ghi archive/DB/project; cần project đang mở.
- Giới hạn: archive ≤ 512 MiB, macro ≤ 16 MiB.

### Notes
- Chưa xác minh native API runtime & tương thích EMA/EMS; CI chỉ kiểm tra association bằng synthetic bytes, không kiểm tra render. Macro là hình sơ đồ nhà sản xuất, không tự động là full wiring diagram.

## [0.8.0.3] - 2026-12 — "Screenshot review (MSI 0.8.4)"

### Fixed
- Cột giá trị bị cắt dù còn chỗ trống: refit chỉ trên list đã layout và khi đổi tab; tooltip đầy đủ giá trị; nút disabled được vẽ tường minh (tương phản tốt hơn).

### Notes
- Build trên 0.8.3; giữ nguyên mọi logic nghiệp vụ. Native title bar/scrollbar và bố cục export compact chưa thay đổi ở bản này.

## [0.8.0.2] - 2026-12 — "UI polish (MSI 0.8.3)"

### Fixed
- Phím mũi tên không hoạt động và dải trắng dưới header bảng thuộc tính: chặn WinForms command/dialog/input key preprocessing trên tab buttons; thay header property native bằng control theme riêng ở cả hai chế độ, giữ nguyên ListView data/selection/copy/scroll và tắt owner-draw rows; divider cột đầu vẫn kéo được.

### Notes
- Test mới chỉ kiểm tra palette header + key preprocessing, chưa phải bàn phím/render thực tế; chưa thay đổi xử lý EDZ.
- `AssemblyVersion`/`FileVersion` 0.8.0.2, MSI 0.8.3; chưa publish/merge.

## [0.8.0.1] - 2026-12 — "Dark tab fix (MSI 0.8.2)"

### Fixed
- UAT MSI 0.8.1: tab WinForms native có nền trắng không đọc được ở Dark mode → thay `TabControl` native bằng shared two-page host; nút tab dùng màu selected/unselected tường minh + điều hướng bàn phím; không đổi gallery/property/business logic.

### Notes
- Assembly/File 0.8.0.1 (Tool 0.8.0); MSI 0.8.2 nâng cấp từ 0.8.1; chưa publish/merge.

## [0.8.0] - 2026-12 — "EDZ UI redesign, preview ảnh (MSI 0.8.0 → sửa bởi 0.8.1)"

### Added
- Layout hai cột dùng chung cho `Nhập EDZ` và `Xuất EDZ`; hai tab `Thuộc tính` / `Xem trước`; bảng thuộc tính giữ nguyên toàn bộ hàng/giá trị/thứ tự/copy/scroll.
- Xem trước ảnh: ảnh lớn giữ tỉ lệ, thumbnail dọc bên phải, zoom; đọc bất đồng bộ có giới hạn; chỉ PNG/JPEG/BMP, archive ≤ 512 MiB, ảnh ≤ 12 MiB / ≤ 12 MP, tối đa 8 ảnh, macro ≤ 16 MiB; không follow UNC/removable/reparse path.
- Import: khớp ảnh theo đúng package/XML/picture trong EDZ. Export: đọc `ARTICLE_PICTUREFILE` cục bộ qua `PathMap`.
- Theme Light/Dark lưu theo user (bản 0.8.0; thay bằng dark-only ở 0.8.0.8).
- MSI 0.8.1: sửa lỗi upgrade Issue #4 (MSI 0.8.0 cài nhưng runtime vẫn 0.7.3) bằng so sánh toàn bộ manifest hash + EPLAN self-test kiểm tra version + staged replacement + journal rollback/commit cleanup; MSI 0.8.1 cho phép nâng cấp từ 0.8.0 lỗi.

### Changed
- Nhóm lại control export thành các section (phạm vi, loại bản ghi, đóng gói, đường dẫn); giữ đủ 6 checkbox loại bản ghi, record mode xuất full type và disable per-part như trước.

### Notes
- Chưa UAT runtime EPLAN đầy đủ ở thời điểm này; chưa hỗ trợ render EMA/EMS độc quyền; EPLAN 2026 runtime chưa xác minh; chỉ dùng DB test. MSI 0.8.0 lỗi không dùng cho production, thay bằng 0.8.1.

## [0.7.3] - 2026-11-15

Sửa thói quen mở dialog **Xuất EDZ**: cây bung hết nhánh ngay khi mở.

### Fixed
- `ExportEdzForm.RebuildTree`: bỏ tự `Expand()` cả 7 nhánh cấp 1 khi mở dialog — cây giờ co gọn (Parts / Accessory list / Accessory placement / Drilling pattern / Connection point pattern / Customer / Manufacturer / supplier). Chỉ `ExpandAll()` khi đang gõ ô **Tìm** để thấy ngay kết quả; xóa từ khóa thì cây tự co lại.
- Không đổi logic tick, xuất EDZ, Nhập EDZ hay chế độ "Theo loại bản ghi".

### Verified
- Build `net48` API 2022.0.3: 0 warning / 0 error; deploy `%APPDATA%\Tool Oumijia\AddIn\2022` (backup `.bak-20261115`).

## [0.7.2] — 2026-11-15

Mở rộng **Xuất EDZ**: cây chọn giờ có đủ 7 nhánh như **Parts Management** của EPLAN, không chỉ part.

### Added
- Cây chọn có đúng thứ tự navigator EPLAN: `Parts (N)` (giữ nguyên cây nhóm sản phẩm cũ) → `Accessory list` → `Accessory placement` → `Drilling pattern` → `Connection point pattern` → `Customer` → `Manufacturer / supplier`.
- Tick được cả 6 loại bản ghi không phải part; nút **Chọn tất cả** / **Bỏ chọn** / **Lấy từ Parts Management** áp dụng cho mọi nhánh. Khóa tick tách riêng theo `Kind + AdoId` nên trùng AdoId giữa hai bảng không lẫn nhau.
- Nhãn địa chỉ hiển thị `ShortName (LongName)` như EPLAN — ví dụ `ABB (ABB)`, `ETN (Eaton)`; panel chi tiết có đầy đủ Tên 1–3, đường, mã bưu chính/thành phố, tỉnh, điện thoại, fax, email, ghi chú.
- Xuất trộn part + bản ghi khác trong **một file EDZ** qua `ExportPartsDatabaseItems`. Nếu EPLAN từ chối, tool tự tách theo loại: `parts.edz`, `*.accessory-lists.edz`, `*.accessory-placements.edz`, `*.drilling-patterns.edz`, `*.connection-point-patterns.edz`, `*.addresses.edz` và báo rõ từng file.
- Tên file tự động: 1 part → mã sản phẩm; 1 bản ghi → tên bản ghi; nhiều mục → `parts.edz`.

### Changed
- Chế độ **"Mỗi part một tệp"** chỉ xuất part: 6 nhánh bản ghi bị làm xám, tick vào sẽ bị chặn kèm thông báo; chuyển sang chế độ này sẽ tự bỏ các bản ghi đã tick.
- Nhãn đổi thành `Parts Database → bản ghi (tick để xuất)` và phạm vi `Mục đã chọn trên cây`.
- Không thay đổi **Nhập EDZ** và chế độ **Theo loại bản ghi**.

### Verified
- Build `net48` với API EPLAN Platform 2022.0.3 (`-p:EplanApi2022=true`): 0 warning / 0 error.
- Deploy thủ công vào `%APPDATA%\Tool Oumijia\AddIn\2022`, backup `*.bak-20261115`.

### Packages
- Chưa đóng gói ZIP; bản cài đặt là DLL build tại chỗ (0.7.2.0).

## [0.7.1] — 2026-11-09

Hotfix cho **Add-in 2022**: dọn 2 nút **Eplan Cloud dashboard** / **Data Portal** bị nhân đôi trong tab Tool Oumijia.

### Fixed
- `AddIn` (2022): khi tạo/Ensure nhóm **Eplan Cloud**, xóa 2 command chết `OumijiaOpenDashboard` / `OumijiaOpenDataPortal` (tàn dư bản thử nghiệm 2026-11-08; các action này không còn được đăng ký nên là nút chết). Trước sửa, phiên bản trước hiển thị 4 nút Cloud (2 native + 2 chết); sau sửa, nhóm đúng 2 lệnh native `XMVCCloudSolutionAction` (`apps.eplan.com`, `dataportal.eplan.com`).

### Verified
- GUI trên EPLAN Electric P8 2022.0.3: nhóm **Quản lý EDZ** = 3 lệnh; nhóm **Eplan Cloud** = 2 lệnh native sau khi khởi động lại (xem `addin.log`: `removed stale cloud command OumijiaOpenDashboard`, `removed stale cloud command OumijiaOpenDataPortal`, `Cloud commands=2`).

### Packages
- `Tool-Oumijia-v0.7.1-2022.zip` — thay `v0.7.0-2022.zip`; Fix chưa có trong v0.7.0.
- `Tool-Oumijia-v0.7.1-2026.zip` — **không có thay đổi logic** so với `v0.7.0-2026.zip`; shared runtime được build lại đánh số build 0.7.1.0 (chỉ assembly version attributes), `ScriptVersion = 0.7.1-script.1`.

## [0.7.0] — 2026-11-09

Bản phát hành cho **EPLAN Electric P8 2022.0.3** (Add-in `net48`) và **EPLAN Education 2026.0.3** (Script Edition, shared runtime mới). Pre-release; chưa nhập thật vào Parts Database trong quá trình phát triển.

### Added
- **Nhập EDZ theo từng part.** Cây `gói EDZ → part` có **checkbox**: tick gói = chọn hết part trong gói; bỏ tick một part = loại nó khỏi lần nhập. Thêm nút toolbar **Chọn hết / Bỏ chọn**; status `Chọn: X/Y part`; nút `NHẬP VÀO PARTS DATABASE ▸` chỉ gửi `MDPartsManagement.ImportParts` các part đã tick. Không tick part nào trong gói → bỏ qua gói đó (log); EDZ preview lỗi vẫn nhập nguyên gói như trước.
- `Oumijia.EdzReader.EdzPackageFilter`: tạo EDZ tạm chỉ chứa `manifest.xml` đã lọc `<package type="part">` + các file được package đó tham chiếu (`items/partxml|picture|document|macro|dxf/...`), rồi nhập tệp tạm; tự xóa sau khi nạp xong; báo locator không tìm thấy trong archive.
- `Oumijia.EdzReader.SevenZipCopyWriter`: writer 7z tối thiểu (một folder, coder Copy) — EDZ tạm là 7z chuẩn, không phụ thuộc 7-Zip/EPLAN's 7z.dll trên máy người dùng.
- `EdzPartInfo.PackageKey` lấy từ `manifest.xml` để lọc đúng part kể cả khi `PARTNR` khác package key.

### Fixed
- `PartXmlParser.HarvestXml` bỏ qua toàn bộ attribute của XML part (`PARTNR`, `MANUFACTURER`, …) → EDZ hợp lệ (ví dụ do Tool xuất) bị báo "Không tìm thấy part trong EDZ" / preview 0 part. Nay attribute được ghi nhận làm property (test: `parts.edz` 15 part FESTO/Rittal; `SIE.6ES7131-4BD01-0AA0.edz` 1 part).
- Nhập EDZ hiển thị chuỗi đa ngôn ngữ thô (`cs_CZ@…;de_DE@…;en_US@…`) và `??_??@X`. Thêm `EdzText.CleanMultiLanguage()` (ưu tiên `en_US` → `de_DE` → đoạn hợp lệ) cho Tên 1/2/3 và mô tả; nhãn cây đổi sang `PARTNR (Designation)`; tooltip giữ nguyên văn bản đầy đủ.
- Xuất EDZ che mất dòng `→ sẽ tạo: …` (`_outputGroup` khởi tạo 126 px trong khi nội dung cần ~138 px; `UpdateModes()` chỉ chạy khi đổi radio). Nay gọi `UpdateModes()` khi dựng form: 158 px (chế độ cây) / 228 px (theo loại bản ghi), panel đáy 340/400 px.

### Changed
- Đồng bộ giao diện Nhập/Xuất qua `EdzDialogStyle`: cùng 1120×780, header 10F bold `#173858`, toolbar 34/28 px, hint 20 px, split 54%, caption trên cây, details 190/320, action row 44 px, nút chính 34 px, log Consolas 8.5F. Title Xuất: `Tool Oumijia — Xuất EDZ`; header: `Parts Database: … — N part`.

### Verified
- Build net48 (Platform 2022.0.3 API): **0 warning / 0 error**; EDZ tạm qua `7z t` ("Everything is Ok") và đọc lại bằng reader; GUI Nhập EDZ trên EPLAN thật: tick/untick part, untick gói, **Chọn hết/Bỏ chọn**, status `15/15 → 14/15 → 0/15`, nút nhập enable/disable; GUI Xuất EDZ không ghi DB/file.
- **Chưa làm:** nhập EDZ thật vào Parts Database (kể cả database test); shared runtime mới trong `Tool-Oumijia-v0.7.0-2026.zip` chưa GUI UAT trên EPLAN Education 2026.0.3.

### Packages
- `Tool-Oumijia-v0.7.0-2022.zip` — Add-in net48 cho Electric P8 2022.0.3.
- `Tool-Oumijia-v0.7.0-2026.zip` — Script Edition cho Education 2026.0.3; shared runtime net48 cập nhật; **chưa GUI UAT trên 2026**.
- Backup build trước khi chép in-place: `%LOCALAPPDATA%\Tool Oumijia\backups\pre-2022-uifix-20261109-104820`.

## [Unreleased]

### In-place test Electric P8 2022.0.3 — 2026-11-08 (chưa Finalize)

- Changed: hai nút **Eplan Cloud dashboard** và **Data Portal** của Tool 2022 không còn bind `XMVCCloudSolutionAction /Url:...` (pane CEF không render); thay bằng action `OumijiaOpenDashboard` / `OumijiaOpenDataPortal` mở trình duyệt mặc định của hệ thống tới `https://apps.eplan.com/` và `https://dataportal.eplan.com/`.
- Ribbon migration: gỡ command Cloud bind `XMVCCloudSolutionAction ... eplan.com` khỏi nhóm Eplan Cloud khi add-in khởi động; thêm lại 2 nút theo action mới (Dashboard → Data Portal).
- Đăng ký: `OumijiaRegister2022.cs`, `OumijiaRegister.cs`, `OumijiaReadReg.cs` đã đăng ký/kiểm tra thêm `OumijiaOpenDashboard` (ordinal 27) và `OumijiaOpenDataPortal` (ordinal 28).
- Không thay đổi `Nhập EDZ`, `Xuất EDZ`, `Menu bar`; không đụng 2026; không thay `libcef.dll`; không WebView2.
- Ghi chú: bản in-place chỉ để test nhanh; muốn phát hành vẫn cần Finalize/Rollback theo `tools/install-all/Install-2022.ps1`.

**Kết quả test in-place (2026-11-08):** không đạt yêu cầu — trình duyệt mở được nhưng tài khoản không có nút tải EDZ trên Data Portal web (entitlement/SSA). Đã rollback về v0.6.0 gốc: khôi phục STATION 2022 từ `pre-2022-inplace-20261108-114443-bc3544ec` (9 file station), chép lại DLL v0.6.0 (`Oumijia.EplAddin.EDZ.dll` = `5B1126186CAC65468609DF8E4D9279C5E0B059C002B834784699BB6B159EF456`), headless Verify với script gốc PASS (`OK: verified ...\AddIn\2022\Oumijia.EplAddin.EDZ.dll`, 2026-11-08T12:19:35). Trạng thái sau rollback = v0.6.0 Finalized như trước khi sửa. Snapshot trước rollback: `pre-2022-inplace2-20261108-121844`.

### UAT Electric P8 2022.0.3 — 2026-11-08

- Fixed: nhóm ribbon **Quản lý EDZ** của bản 2022 được rebuild khi không đúng 3 lệnh; loại bỏ nút `Data Portal` thứ tư bị "chết" và hết thông báo trùng menu ID `47002`.
- Fixed: Finalize 2022 giữ `2022.staging` hợp lệ trong lúc đăng ký bản final, chỉ xóa staging sau khi register/verify/self-test PASS; tránh lỗi headless EPLAN exit code khác 0 khi STATION còn trỏ tới staging đã bị move. State cuối `Finalized` xác nhận lúc 2026-11-08 09:28.
- Verified: Stage backup 389 file SHA-256, register/verify/self-test PASS; ribbon đúng **3 + 2** sau restart.
- Verified: form **Nhập EDZ** preview 3 gói test (`Preview: 3 | Lỗi: 0`, không ghi Parts Database); form **Xuất EDZ** nạp 649 part, 0 chọn, không ghi file.
- Documented limitation: Cloud native `XMVCCloudSolutionAction` và fallback `GfDialogManagerShow` vẫn mở pane, nhưng CEF của EPLAN 2022.0.3 không parse được JS hiện tại (`SyntaxError: Unexpected token '{'`), nên pane trắng/`Loading...`. Không dùng WebView2 thay thế; xem `docs/UAT-2022-2026-11-08.md`.
- Chưa UAT EPLAN 2026 trên máy này; chưa nhập EDZ vào Parts Database production.

## [0.6.0-rc.1] - 2026-11-07 — Pre-release Education 2026 (chưa đủ UAT ổn định)

### Added
- `docs/AGENT-HANDOFF-2026-11-07.md`: kế hoạch, công nghệ, nguồn chứng cứ, lịch sử sửa đổi, ma trận UAT và cách rollback cho AI Agent tiếp tục.
- Smart installer/uninstaller có `EplanTargets.ps1`, `-ListInstalled` (read-only), `-TargetW3u`; test fixture hai variant trong `tools/install-all/Test-EplanTargets.ps1`.

### Changed
- Ribbon Script/Add-in: nhóm **Quản lý EDZ** là nhóm đầu, đúng ba nút **Nhập EDZ → Xuất EDZ → Menu bar** xếp dọc; dọn nhóm cũ **Nhập EDZ** và Portal trùng trong EDZ, giữ bảy nút native ở nhóm **Eplan Cloud** cùng tab Cloud gốc.
- Bộ cài candidate từ chối target khác Education 2026.0.3 (Script Edition), từ chối chọn W3u đầu tiên khi có nhiều bản, chặn cài khi EPLAN đang chạy và sao lưu settings/runtime có SHA-256 trước khi ghi. Không dùng ngầm DLL cũ ở `bin\Release` khi cài từ repo. Uninstaller chỉ gỡ đăng ký trong target và **giữ runtime chung**. `pack.ps1` kèm helper và từ chối Add-in DLL cũ hơn source.
- Build RC.1 chuyển cả ba project sang `net481` khi truyền `-p:EplanTargetFramework=net481` cho API EPLAN 2026.0.3; đồng bộ assembly dependencies SharpCompress để hết cảnh báo xung đột. Gói RC.1 buộc chọn output `net481`.

### Verification / chưa kiểm thử
- Script + Add-in compile-check C# 5 PASS với API EPLAN 2026.0.3. Script runtime đã sao lưu/deploy; GUI UAT Education 2026.0.3 đạt ba nút, một Data Portal trong tab Tool, Portal native kéo/đóng/mở lại, Menu bar báo giới hạn và hai form mở/đóng không ghi dữ liệu. Backup 60 file/hash và kết quả chi tiết trong `docs/AGENT-HANDOFF-2026-11-07.md`.
- Target discovery/selection fixture PASS, list thật chỉ Education 2026.0.3; installer từ chối ghi khi EPLAN đang mở, hash runtime không đổi. **Chưa chạy installer/uninstaller headless thực tế**, chưa deploy/UAT Add-in mới, chưa UAT phiên bản EPLAN khác, sáu nút Cloud khác hay nhập EDZ vào DB test. RC này chỉ dành cho thử nghiệm, không gắn nhãn bản ổn định.
- Add-in/shared DLL build `net481` với API 2026.0.3 PASS (0 warning/error), parser đọc EDZ ZIP giả lập PASS; 45 file trong gói RC.1 so hash SHA-256 với stage đều khớp. Add-in và bytes Script RC vẫn chưa GUI UAT.

## [0.6.0] - 2026-11-06 — “Bỏ WebView2, dùng Data Portal native của EPLAN”

### Added
- Wrapper native cho nút **Data Portal** ở cả hai edition: tìm `XDataPortalNavigatorToggle` bằng `ActionManager.FindAction` rồi `Execute` — dùng đúng phiên EPLAN đã đăng nhập.
- Fallback rõ ràng khi action native không khả dụng: hộp thoại hướng dẫn mở **Eplan Cloud → Data Portal**, ghi chi tiết vào `addin.log`.
- `EnsurePortalCommand` tự dọn command ribbon cũ (`Data Portal Web`, command bind trực tiếp native) khi nâng cấp.

### Changed
- Ribbon còn đúng bốn lệnh: `Nhập EDZ | Xuất EDZ | Data Portal | Menu bar`.
- Script Edition lên `0.6.0-script.1`; Add-in lên `0.6.0`.
- `%APPDATA%\Tool Oumijia\Portal` tiếp tục là shared runtime nhưng chỉ còn `Oumijia.EplanUi`, `Oumijia.EdzReader`, SharpCompress và dependency .NET.
- Installer Add-in/Script/Tool tự lọc và xóa DLL PortalHost/WebView2 còn sót.
- Installer Script/Tool chuyển script 0.5.0 `Scripts\ToolOumijia.cs` vào backups; register script loại mục cũ khỏi danh sách tự nạp để EPLAN chỉ chạy một bản Tool Oumijia.
- `pack.ps1` mặc định `0.6.0`, bỏ yêu cầu WebView2Loader và yêu cầu `docs/releases/v0.6.0.md`.

### Removed
- Toàn bộ `src/Oumijia.PortalHost` (WebView2 Data Portal) khỏi source và gói phát hành.
- Nút **Data Portal Web**, code precheck WebView2/mạng, đọc file tải về và tự mở hộp Nhập.
- Profile WebView2 của Tool và log `data-portal-downloads-*.csv`.
- Yêu cầu WebView2 Runtime trong installer/docs.

### Verification
- Script C# 5 compile-check PASS với EPLAN 2026.0.3 Bin (`csc /langversion:5`, EXIT=0).
- Add-in compile-check PASS với EPLAN 2026.0.3 Bin + shared runtime (`csc`, DLL 19.968 bytes).
- Chưa UAT runtime nút Data Portal native sau khi restart EPLAN; wrapper đã xử lý trường hợp action không tồn tại.

## [0.5.3] - 2026-11-06 — “Data Portal native-first, Menu bar rõ ràng, ribbon gọn”

### Added
- Nút **Data Portal** (native) trỏ vào `XDataPortalNavigatorToggle` khi EPLAN có action này (đã kiểm chứng trên EPLAN Education 2026.0.3: Data Portal native tab Eplan Cloud mở được, đã đăng nhập, tìm được 2.445.594 parts); nút **Data Portal Web** giữ WebView2 `dataportal.eplan.com` để tải EDZ về thư mục Tool.
- Script/Add-in dò ribbon khi tạo (`Ribbon probe` trong `addin.log`) cho `XDataPortalNavigatorToggle` và `MfToggleMainMenuAction`; có thì bind trực tiếp, không có thì fallback có thông báo.
- PortalHost: log `portal.log`, timeout 30 giây phát hiện kẹt `Loading...`, nút **Đăng nhập EPLAN ID** (`login.eplan.com`) và **Thử lại** trong fallback, giữ SSO (`*.eplan.com`, `*.microsoftonline.com`, `*.live.com`) cùng cửa sổ.

### Changed
- Nhóm ribbon đổi tên **“Quản lý EDZ” → “Nhập EDZ”** (theo yêu cầu người dùng), bỏ dấu `...` ở nhãn nút (Nhập EDZ, Xuất EDZ, Data Portal, Data Portal Web, Menu bar); tự dọn nhóm cũ khi nâng cấp.
- Script Edition lên `0.5.3-script.1`; Add-in thêm action `OumijiaToggleMainMenu` (ordinal 26) và cập nhật `OumijiaRegister.cs`.

### Fixed
- **Data Portal Web kẹt `Loading...`**: đã rõ nguyên nhân chính là WebView2 dùng profile riêng chưa đăng nhập EPLAN ID (khác phiên native đã đăng nhập KL), cộng popup SSO có thể bị ẩn sau cửa sổ modal. Nay có timeout + fallback + log để chẩn đoán thay vì treo không rõ.
- **Menu bar chết lặng trên EPLAN 2026**: đã kiểm chứng `MfToggleMainMenuAction` không còn chuỗi trong Bin 2026.0.3; nút nay báo rõ + hướng dẫn dùng ribbon EPLAN thay vì im lặng.

### Verification
- Script C# 5 compile-check PASS với EPLAN 2026.0.3 Bin (`csc /langversion:5`, EXIT=0).
- Chưa build lại DLL Add-in/PortalHost trên máy này (không có .NET SDK; máy chạy Script Edition do không có API license) — cần build/pack trên máy có SDK + EPLAN 2022/2026 rồi UAT trước phát hành.

## [0.5.2] - 2026-11-06 — “Data Portal và Nhập EDZ mới”

### Added
- Nút **Data Portal…** trong ribbon Tool Oumijia cho Add-in và Script Edition.
- Cửa sổ Data Portal chính thức bằng WebView2; người dùng tự đăng nhập, không lưu credential.
- Chọn và ghi nhớ thư mục tải; có thể chuyển các `.edz` tải xong sang hộp Nhập EDZ.
- Fallback mở Data Portal trong trình duyệt khi WebView2 lỗi/thiếu.
- Reader cục bộ cho `.edz`: hiển thị tên thiết bị, hãng và mã hàng trong dialog Nhập.
- Giao diện Nhập EDZ hai cột; lưới part chọn dòng; file lỗi vẫn nằm trong danh sách nhập.

### Changed
- Ribbon có đúng 4 lệnh: Nhập EDZ, Xuất EDZ, Data Portal, Menu bar.
- `Oumijia.EplanUi` dùng chung cho Add-in và Script Edition để cả hai editions chạy đúng cùng UI.
- `Oumijia.EdzReader` dùng chung để đọc metadata EDZ; package bổ sung SharpCompress với giấy phép mã nguồn mở.
- Installer cài cả component dùng chung và dọn chúng khi gỡ cài.

### Verification
- Build Add-in với EPLAN Platform 2022.0.3; C# 5 compile-check Script.
- EDZ reader unit smoke test trên các package tổng hợp cũ: tên/hãng/mã hàng đọc thành công.
- Chưa UAT thực tế Data Portal hoặc nhập tệp tải về trong EPLAN; chưa tạo tag/GitHub Release.


## [0.5.1] - 2026-11-05 — "Native tick chọn part"

### Fixed
- **Ô tick trong dialog Xuất EDZ không hiện dấu ✓** trên các máy người dùng.
  Tick tự vẽ bị TreeView Windows bỏ qua/cập nhật không ổn định; cây giờ dùng
  **checkbox gốc của TreeView** (`CheckBoxes = true`), luôn hiển thị rõ.
- Chọn/bỏ chọn theo nhóm vẫn áp dụng cho cả nhánh; dòng đã chọn in đậm.
- Áp dụng cho cả add-in và Script Edition.

## [0.5.0] - 2026-11-04 — "Script Edition (cho máy không có API license)"

### Added
- **Script Edition** (`script\ToolOumijiaScript.cs`): bản port đầy đủ của add-in sang EPLAN Scripting
  (C# 5) — chạy **KHÔNG cần EPLAN API license**, không cần ký assembly:
  - Đủ 2 dialog (nhập EDZ + xuất EDZ với cây nhóm, panel chi tiết, loại bản ghi)
  - Ribbon tạo ở `Eplan.EplApi.OnMainStart` (+ `OnLoadWorkspace`/`OnResetRibbon` trên bản mới)
  - Actions riêng: `OumijiaScriptImportEdz` / `OumijiaScriptExportEdz` / `OumijiaScriptSelfTest`
- **Đăng ký script tự nạp** (`OumijiaRegisterScript.cs`): tự ghi `STATION.EplanEplApiScriptGui.Scripts`
  (đã kiểm chứng persist + loader tự nạp; action `RegisterScript` của EPLAN 2022 không ghi gì — bẫy đã tránh);
  gỡ đăng ký bằng cùng cơ chế + file cờ
- **Installer thông minh** (`Install-Tool-Oumijia.bat`): thử bản add-in → self-test headless →
  nếu bị EPLAN vô hiệu hóa (thiếu license) → tự gỡ add-in + chuyển cài Script Edition + kiểm chứng;
  gỡ cả hai bản bằng `Uninstall-Tool-Oumijia.bat`
- Gói release chứa **CẢ HAI bản**: `addin\` + `script\` + installer thông minh + README chọn bản

### Fixed
- **Nhập EDZ lỗi `S030060: Invalid scheme`**: tự dò field-mapping scheme
  (`USER.PartsManagementGui.FieldMapping.LastUsed` → fallback `Standardvorgabe EPLAN` →
  tên đọc từ chính thông báo lỗi). Đã kiểm chứng: re-import 1 part OK — áp dụng cho cả 2 bản
- **Đích xuất "Một file EDZ"**: chỉ chọn THƯ MỤC; tên file **tự động theo mã sản phẩm** (1 part chọn)
  hoặc `parts.edz` (nhiều part); dòng xem trước "→ sẽ tạo: …" cập nhật realtime; hỏi **ghi đè**
  khi file tồn tại; **nhớ thư mục** cho lần sau — áp dụng cho cả 2 bản

### Notes
- Script Edition cần EPLAN có reference `Eplan.EplApi.MasterData` cho script compiler — có trên
  các bản EPLAN mới (đã kiểm chứng trên **2026.0.3**); EPLAN cũ (vd 2022) dùng bản add-in
  (chạy tốt không cần license). Installer thông minh tự chọn bản phù hợp.
- Debug lỗi compile script: xem `C:\Users\Public\EPLAN\Electric P8\EplLog.eldb` (mã S04600x + chi tiết CSxxxx).

## [0.4.0] - 2026-11-04 — "Hoàn thiện theo UAT"

### Added
- **Panel chi tiết** trong dialog Xuất (như EPLAN Overview): bấm part/nhóm → bảng
  Thuộc tính/Giá trị (mã hàng, type/order/ERP, hãng, nhà cung cấp, nhóm 3 cấp,
  tên 1/2/3, mô tả, eCl@ss, EAN, macro, kích thước, ngày/người tạo & sửa); nháy đúp = copy
- **Chế độ xuất "Theo loại bản ghi (như EPLAN)"**: tick chọn Parts / Accessory list /
  Accessory placement / Drilling pattern / Connection point pattern /
  Customer+Manufacturer+Supplier — dùng `MDPartsManagement.ExportParts` (cờ đã kiểm chứng
  thực tế bằng giải nén EDZ đối chiếu số liệu database)
- Ô đích xuất **tự điền sẵn** `Documents\parts.edz`; nhãn database gọn (`ESS_part001.alk — 647 part`)
- Kiểm tra **construct UI offscreen** trong `OumijiaDiagParts` (bắt lỗi khởi tạo/layout)

### Changed
- **Dialog Nhập đơn giản hóa**: bỏ hàng tùy chọn (Chế độ nhập / Nhận dạng part / Ngôn ngữ phụ);
  cố định mặc định hợp lý — cập nhật + thêm mới, theo mã hàng
- Dialog Xuất: layout làm lại bằng TableLayoutPanel + Dock (không còn toạ độ tuyệt đối/neo phải
  dễ khuất); dòng đã chọn **in đậm**; đếm "Đã chọn: N part" luôn hiển thị

### Fixed
- **Tick chọn không hiện dấu ✓** (dù đã đếm đúng): buộc vẽ lại TreeView (`Invalidate/Update`)
  sau mỗi thay đổi trạng thái + in đậm dòng đã chọn làm chỉ báo phụ
- **Nút "XUẤT RA EDZ ▸" và "Chọn…" bị khuất** khỏi vùng nhìn (layout neo toạ độ cũ) — nay
  luôn ở đúng vị trí (nút Xuất neo phải hàng "Đã chọn" bằng bảng layout)
- **Crash khi mở dialog Xuất** (`SplitterDistance must be between Panel1MinSize and…`) —
  bắt được nhờ construct-test, sửa bằng cách áp dụng min-size trong `OnShown` có guard

## [0.3.0] - 2026-11-04 — "Add-in duy nhất"

### Removed (BREAKING)
- **Bỏ hoàn toàn app standalone (`.exe`)** theo yêu cầu người dùng — chỉ còn add-in trong EPLAN:
  - Xóa `src/Oumijia.Tool`, `src/Oumijia.Core`, `tests/`, `examples/`, `src/Oumijia.Register`,
    `tools/make-samples.ps1`, solution file và CI workflow
  - Bỏ nút "Cửa sổ Tool Oumijia" + action `OumijiaOpenTool` khỏi ribbon

### Added
- **Dialog Xuất EDZ v2**: chọn part bằng **cây nhóm kiểu navigator EPLAN**
  (Nhóm sản phẩm → nhóm → phân nhóm → hãng → part), checkbox 3 trạng thái (chọn/một phần/bỏ),
  ô tìm kiếm theo mã hàng/tên/hãng, nút *Chọn tất cả / Bỏ chọn / Lấy từ Parts Management*,
  đếm "Đã chọn: N part"; xuất **1 file `parts.edz`** hoặc **mỗi part 1 file** — giống EPLAN
- `OumijiaDiagParts` — action chẩn đoán headless: mở Parts Database, đo tốc độ đọc part
  (647 part ~80 ms), tóm tắt cây nhóm, smoke-export 25 part ra EDZ
- Script chẩn đoán: `tools/eplan-scripts/OumijiaRibbonDiag.cs` (liệt kê ribbon tabs)
  và `OumijiaReadReg.cs` (đọc lại giá trị registration thực tế)
- Gói release **add-in-only** `Tool-Oumijia-AddIn-vX.zip` (~26 KB thay vì 67 MB)

### Fixed
- **Registration bị giá trị lịch sử "đè"**: script đăng ký giờ **xóa key trước khi ghi**
  (delete-first) + đọc lại xác nhận (VERIFY) — khắc phục triệt để việc EPLAN vẫn nạp DLL cũ
  từ đường dẫn khác (vd đăng ký thủ công qua dialog "API add-ins" với path bản giải nén)
- Hiển thị tên nhóm/hãng/tên part: dùng `MDPropertyValue.GetDisplayString().GetStringToDisplay()`
  — nhóm hiện đúng tên ("Electrical engineering / PLC / General") thay vì mã số,
  tên part hiện đúng một ngôn ngữ ("LOGO! 24RC") thay vì chuỗi đa ngôn ngữ trộn

### Notes
- Script đăng ký tự dọn key `OumijiaOpenTool` cũ khi chạy lại; chạy lại installer là đủ để nâng cấp.

## [0.2.0] - 2026-11-04

### Added — EPLAN add-in (`Oumijia.EplAddin.EDZ`)
- Real EPLAN add-in (net48, x64) with the ribbon tab **"Tool Oumijia"**:
  - **Nhập EDZ…** — batch import of EDZ packages into the parts database via the official
    `MDPartsManagement.ImportParts` API (converter `IXPartsImportExportEdz`) with import modes
    (append only / update only / update + append), identifier options, and a CSV audit log.
  - **Xuất EDZ…** — export parts to EDZ via `MDPartsDatabase.ExportParts(..., DataFormat.EDZ)`,
    whole database or current selection, single file or one file per part.
  - **Cửa sổ Tool Oumijia** — opens the standalone tool.
- Headless add-in installer (`addin/Install-AddIn.bat`): copies the DLL and registers the add-in by
  running a small EPLAN script through `W3u.exe … ExecuteScript` — verified end-to-end on EPLAN
  Platform 2022.0.3 (load → ribbon → command-line action → clean exit). Uninstall included.
- Registration reference script (`tools/eplan-scripts/OumijiaRegister.cs`) documenting the complete
  EPLAN registration surface (module + per-action `Services.AsmActions` entries, `@` escape rule).
- `Oumijia.Register` console utility (status/read + experimental offline registration; note: EPLAN
  does not persist offline settings writes — the script installer is the supported path).

### Changed
- **EDZ-only focus**: Export scan and Import queue now handle only `.edz` files; the EMA/EMP/EMS
  handling was removed from the UI (per user decision).
- Version bumped to 0.2.0; release packaging bundles the `addin/` folder with an integrity note.

### Fixed
- (add-in) `IEplAction.OnRegister(ref string, ref int)` signature corrected for EPLAN 2022.

## [0.1.0] - 2026-11-04

### Added
- **Export workflow**: scan inbox folders for `.edz` / `.ema` files, show a selection table
  (manufacturer, category, part number, editable destination), and file the selection into a
  managed library tree (`<root>/<Manufacturer>/<Category>/<file>`).
- **EDZ reader** (`Oumijia.Core.Edz`): container detection (ZIP + 7z), tolerant part-XML
  metadata harvesting (manufacturer, part/type/order number, product group, eCl@ss),
  attachment inventory (macros, documents, DXF, images).
- **Rule-based classifier** with 25+ built-in categories and manufacturer alias/suffix
  normalization; fully configurable through `rules.json` (auto-generated on first run).
- **Safe library writer**: conflict policies `Rename` (default), `Skip`, `Overwrite`;
  identical-content detection (SHA-256); move or copy; CSV audit log.
- **Macro installer**: copy `.ema/.emp/.ems` into the EPLAN master-data macro folder
  (auto-detection of common locations + manual override).
- **Manual override memory** (`overrides.json`): edited destinations are remembered per file name.
- **WinForms application** (Vietnamese UI) with Export / Import / Settings tabs; multi-target
  `net8.0-windows` (standalone) + `net48` (for the EPLAN add-in to reuse the same UI).
- **EPLAN add-in scaffold** (`src/Oumijia.EplanAddIn`): `IEplAddIn` entry point + `OumijiaOpenTool`
  action; buildable on machines with an EPLAN installation (see docs/BUILD.md).
- **Test suite**: 25+ xUnit tests covering the EDZ reader (ZIP + real 7z), classifier,
  library writer and the committed synthetic example packages.
- **Tooling**: `tools/pack.ps1` (self-contained release zip + hashes),
  `tools/make-samples.ps1` (synthetic EDZ examples), GitHub Actions CI.

### Notes
- The tool parses only factual part data and never reproduces EPLAN proprietary
  macro geometry (`.ema` is treated as an opaque attachment).
- Vendor data is never committed to this repository; `examples/` contains synthetic files only.

[Unreleased]: https://github.com/wuwenhou/Tool-Oumijia-EPLAN/compare/v0.7.1...HEAD
[0.7.1]: https://github.com/wuwenhou/Tool-Oumijia-EPLAN/releases/tag/v0.7.1
[0.7.0]: https://github.com/wuwenhou/Tool-Oumijia-EPLAN/releases/tag/v0.7.0
[0.6.0]: https://github.com/wuwenhou/Tool-Oumijia-EPLAN/releases/tag/v0.6.0
[0.5.3]: https://github.com/wuwenhou/Tool-Oumijia-EPLAN/releases/tag/v0.5.3
[0.5.2]: https://github.com/wuwenhou/Tool-Oumijia-EPLAN/releases/tag/v0.5.2
[0.5.1]: https://github.com/wuwenhou/Tool-Oumijia-EPLAN/releases/tag/v0.5.1
[0.5.0]: https://github.com/wuwenhou/Tool-Oumijia-EPLAN/releases/tag/v0.5.0
[0.4.0]: https://github.com/wuwenhou/Tool-Oumijia-EPLAN/releases/tag/v0.4.0
[0.3.0]: https://github.com/wuwenhou/Tool-Oumijia-EPLAN/releases/tag/v0.3.0
[0.2.0]: https://github.com/wuwenhou/Tool-Oumijia-EPLAN/releases/tag/v0.2.0
[0.1.0]: https://github.com/wuwenhou/Tool-Oumijia-EPLAN/releases/tag/v0.1.0
