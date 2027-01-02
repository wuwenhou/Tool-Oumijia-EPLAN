# Tool Oumijia — EPLAN Edition

**Add-in / Script cho EPLAN: nhập/xuất `.edz`, xem trước EDZ (thuộc tính, ảnh, sơ đồ), tra cứu & tải EDZ từ Kho EDZ OUMIJIA và mở Data Portal native của EPLAN.**

> **Trạng thái (cập nhật 2027-01-02) — v0.8.0.9, pre-release.** Giao diện đã được **redesign dark-only** theo 4 mockup đã duyệt: `Thư viện EDZ` (Kho EDZ), `Nhập EDZ`, `Xuất EDZ` và hộp thoại `Cách xuất`. Bản này bổ sung đồng bộ toàn bộ danh mục metadata về máy (lưu cục bộ để tìm kiếm trong máy); file EDZ chỉ tải khi bấm Tải & nhập EDZ, tối đa 10 file mỗi lần. Source build sạch (`0 warning / 0 error`) với API EPLAN Platform 2022.0.3; kiểm chứng local bằng `tests/EdzUiSmoke` (PASS), integration harness **64/64 PASS** (C# flow 27 check + UI 17 check) và render offscreen 11 ảnh khớp mockup. **Chưa mở lại EPLAN GUI thật sau redesign**; đang chờ QA retest đợt 2 theo [docs/HANDOFF-TEST-TOOL.md](https://github.com/wuwenhou/oumijia-cloudflare/blob/main/docs/HANDOFF-TEST-TOOL.md). Chi tiết: [CHANGELOG.md](CHANGELOG.md).
>
> **Giới hạn đã biết:** **nhập thật vào Parts Database chưa được test** — chỉ dùng Parts Database thử nghiệm cho tới khi Owner chỉ định DB test và QA xác nhận. Script Edition `0.8.0-script.1` dùng chung UI mới nhưng chưa UAT lại trên EPLAN Education 2026.0.3 sau redesign.

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11-informational)

## Trạng thái kiểm thử (2026-12-28)

| Hạng mục | Kết quả |
|---|---|
| Build Add-in `net48` / API 2022.0.3 (`-p:EplanApi2022=true`) | **0 warning / 0 error** — `AssemblyVersion`/`FileVersion` 0.8.0.9 |
| `tests/EdzUiSmoke` (headless UI components) | **PASS** |
| Integration harness (repo `oumijia-cloudflare`) | **64/64 PASS** — gồm C# flow 27 check, UI 17 check, Worker/admin/Sync Agent |
| Render offscreen 11 ảnh (`Thư viện EDZ`, `Cấu hình`, `Nhập EDZ`, `Xuất EDZ`, `Cách xuất`) | Khớp mockup (kích thước, đường kẻ, divider, giá trị cột); chưa phải GUI EPLAN thật |
| QA đợt 1 trên máy khách (báo cáo 27/12) | A1–A4, B1–B3, B5, C1 **PASS**; B4 tải + SHA-256 PASS / **import EPLAN BLOCKED** (chưa có Parts Database thử nghiệm); C2 BLOCKED (không bắt buộc); C3 PASS kèm 3 lỗi UI/UX đã sửa ở bản 28/12 |
| QA retest đợt 2 (redesign + 3 sửa C3) | **Chưa chạy** |

## Hai edition — Add-in hay Script?

| | **Add-in** | **Script Edition** |
|---|---|---|
| Công nghệ | DLL add-in (`net48`, x64) | EPLAN Scripting (C# 5, nạp shared UI qua reflection) |
| Yêu cầu | EPLAN API license hoặc bản cho phép DLL chưa ký (vd 2022.0.3) | Không cần API license |
| Phạm vi | `Nhập EDZ`, `Xuất EDZ`, **`Kho EDZ`** (action `OumijiaEdzLibrary`, ordinal 34), `Menu bar`, Cloud native | `Nhập EDZ`, `Xuất EDZ`, Data Portal; **không có `Kho EDZ`** |
| UAT | Electric P8 2022.0.3; bản redesign 28/12 chưa mở lại GUI thật | Education 2026.0.3 (UAT trước redesign); chưa UAT lại bản 28/12 |

Ribbon tab **Tool Oumijia**:

```text
Quản lý EDZ:  Nhập EDZ → Xuất EDZ → Kho EDZ → Menu bar
Eplan Cloud:  lệnh native của EPLAN (2026: 7 lệnh, gồm Data Portal; 2022: Dashboard + Data Portal)
```

## Tính năng

### Kho EDZ — `Thư viện EDZ` (Add-in; kênh production v0.3.1)

Tra cứu part trong kho EDZ OUMIJIA rồi tải file `.edz` về máy để nhập vào EPLAN. Chỉ tải được khi có **license key hợp lệ** do chủ Tool cấp:

- Ribbon **Tool Oumijia → Kho EDZ** mở form **`Thư viện EDZ`** (dark-only, client 1234×690, tối thiểu 1040×640).
- **`Cấu hình`** (hộp thoại 680×340): nhập `Worker URL` và `License key` (`OUM-XXXX-XXXX-XXXX-XXXX`), nút **`Kiểm tra`** / **`Lưu`**. Tool chỉ lưu `Worker URL` + session token (mã hoá DPAPI `CurrentUser`), **không lưu License key**; session có hiệu lực 30 ngày.
- **`Tìm kiếm`**: nhập tên part (tên file EDZ bỏ đuôi `.edz`, không phân biệt hoa/thường/khoảng trắng/đuôi, ví dụ `BAL.BCC0CPR`) → gọi Worker `GET /api/v1/edz/lookup?name=…`, hiển thị kết quả và chi tiết part bên phải (`Danh sách Part`).
- **`Yêu cầu tải`**: gọi tra cứu lại part đang chọn (Worker ghi demand nếu part còn `pending`) rồi thêm part vào **danh sách part chờ tải** ở cột trái (có checkbox). Part `pending` sẽ được backend cache-fill từ Telegram lên R2; bấm `Tìm kiếm` lại sau ít phút.
- **`Tải & nhập EDZ`**: chỉ tải các part **đã tick**; tải trực tiếp từ R2 private qua signed URL ngắn hạn (30–300 giây, mặc định 300), **xác minh kích thước + SHA-256**, rồi mở hộp thoại **`Nhập EDZ`** với các file đã tải để xác nhận nhập.
- **`Nhật ký`**: mở cửa sổ nhật ký đầy đủ (footer chỉ giữ 1 dòng log mới nhất + nút chính).

Kiến trúc kênh (repo riêng [`wuwenhou/oumijia-cloudflare`](https://github.com/wuwenhou/oumijia-cloudflare), **private**): Worker v0.3.1 + D1 (license key băm HMAC, demand/cache) + R2 private `oumijia-edz` (catalogue shard JSON + cache EDZ, trần 8 GiB — chạm ngưỡng tự purge prefix `edz/`) + Sync Agent v0.3.0 trên server Ubuntu (chỉ sync catalogue + cache-fill EDZ từ Telegram `edz-lite`). Toàn bộ logic EPLAN/EDZ của Tool giữ nguyên.

> Lưu ý: `docs/EDZ-LIBRARY-V1.md` là tài liệu của bản EDZ Library v1 cũ (API Tailscale/`edz-lite` trước khi chuyển sang Worker + D1 + R2).

### Nhập EDZ

- Chọn nhiều tệp `.edz`; cây **gói → part** có checkbox: tick gói = chọn hết part trong gói, bỏ tick 1 part = loại part đó.
- Toolbar: **`Thêm tệp` / `Chọn hết` / `Bỏ chọn` / `Nhật ký`** (đã bỏ `Thêm thư mục`, `Xóa gói chọn`, `Xóa hết`).
- Xem trước EDZ cục bộ trước khi nhập: tab **`Thuộc tính`** (bảng Thuộc tính | Giá trị, copy được) và tab **`Xem trước`** (ảnh và sơ đồ nếu có).
- Khi chỉ chọn một phần gói, Tool tự sinh EDZ tạm (`manifest` đã lọc + file tham chiếu, writer 7z nội bộ) rồi tự xóa sau khi nạp.
- Footer hiển thị `Đã nạp: {gói} gói | Chọn: {part}/{tổng} part | Lỗi: {lỗi}` + nút chính **`Nhập EDZ`**.
- Nhập qua API chính thức `MDPartsManagement.ImportParts` (converter `IXPartsImportExportEdz`), mặc định cập nhật + thêm mới.
- EDZ lỗi không làm hỏng danh sách; lỗi hiển thị trong log, các gói hợp lệ vẫn nhập được.

### Xuất EDZ

- Cây nhóm đủ **7 nhánh** như Parts Management: `Parts (N)` → `Accessory list` → `Accessory placement` → `Drilling pattern` → `Connection point pattern` → `Customer` → `Manufacturer / supplier`; tick được cả part lẫn 6 loại bản ghi.
- Toolbar: **`Chọn hết` / `Bỏ chọn` / `Nhật ký` / `Cách xuất`**; ô tìm kiếm lọc cây; tab **`Thuộc tính`** / **`Xem trước`** (ảnh + sơ đồ) cho mục đang chọn.
- Footer hiển thị số part đã chọn hoặc chế độ `Theo loại bản ghi (N loại được chọn)` + nút chính **`Xuất EDZ`**.
- Hộp thoại **`Cách xuất`** (840×310 cho cây / 840×400 cho theo loại bản ghi, tự co giãn chiều cao) gom toàn bộ tùy chọn xuất: phạm vi, loại bản ghi, đóng gói, thư mục đích; nút **`Xong`**.
- Xuất trộn part + bản ghi trong một file qua `ExportPartsDatabaseItems`; nếu EPLAN từ chối thì tự tách `parts.edz`, `*.accessory-lists.edz`, `*.drilling-patterns.edz`, `*.addresses.edz`…
- Chế độ **`Theo loại bản ghi`** giữ nguyên hành vi EPLAN (`MDPartsManagement.ExportParts`).
- Đã bỏ khỏi giao diện: `Lấy từ Parts Management`, `Chỉ tải EDZ` và khối chọn thư mục ở đáy form.

### Xem trước EDZ (ảnh & sơ đồ)

- **Ảnh raster**: PNG/JPEG/BMP — ảnh lớn giữ tỉ lệ + dải thumbnail dọc bên phải, zoom; chỉ nhận ảnh khớp chính xác package/XML EDZ (import) và property `ARTICLE_PICTUREFILE` qua `PathMap` (export).
- **Sơ đồ** (từ MSI 0.8.5 / assembly 0.8.0.4): tab **`Xem trước` → `Sơ đồ điện`** dùng `DrawingService` của EPLAN (cần project đang mở), các chế độ `Nhiều dây` / `Một dây` / `Tổng quan` (MultiLine / SingleLine / Overview), biến thể 1–16, fit/zoom. Macro lấy từ `ARTICLE_GROUPSYMBOLMACRO` qua `PathMap` (export) hoặc đúng package/XML/macro trong EDZ (import).
- Giới hạn preview: archive ≤ 512 MiB, ảnh ≤ 12 MiB và ≤ 12 MP, tối đa 8 ảnh, macro ≤ 16 MiB; không follow reparse/UNC/removable path. Không tái tạo hình học EMA/EMS độc quyền; EMA/EMS rendering chưa được kiểm chứng đầy đủ trong CI (chỉ synthetic bytes) — cần UAT trên EPLAN thật.

### Giao diện (redesign 28/12/2026)

- **Dark-only** theo 4 mockup đã duyệt: `Thư viện EDZ`, `Nhập EDZ`, `Xuất EDZ`, `Cách xuất`; bỏ nút chuyển Sáng/Tối.
- Title bar tối native của Windows qua DWM (giữ minimize/maximize/close/kéo/snap).
- Bảng màu/font tập trung tại `EdzDialogStyle.cs` + `EdzTheme.cs`; bảng thuộc tính owner-draw (`EdzPropertyList`); footer 1 dòng log + nút chính (`EdzFooterBar`); hộp thoại `Nhật ký` đầy đủ; tabs `Thuộc tính` / `Xem trước` (`EdzPreviewPanel`).
- Hộp thoại `Cấu hình` (680×340) để nhập `Worker URL` + `License key`.

### Data Portal

- Nút **Data Portal** trong nhóm **Eplan Cloud** của tab Tool Oumijia dùng lệnh của EPLAN (bản 2026 clone command native theo tên lúc chạy; phiên do EPLAN quản lý).
- Không có WebView2/PortalHost/credential riêng của Tool. Tải `.edz` theo quyền tài khoản EPLAN rồi dùng **`Nhập EDZ`** để nhập.
- Nếu lệnh Cloud chưa sẵn sàng, mở trực tiếp **Eplan Cloud → Data Portal** ở tab gốc.

## Bắt đầu nhanh

1. Đóng EPLAN. Chỉ dùng bản pre-release trên máy thử nghiệm chấp nhận rủi ro; luôn backup trước khi cập nhật.
2. Cài từ bộ cài/bàn giao hiện có (`Install-AddIn.ps1` hoặc `Install-Tool-Oumijia.bat -ListInstalled` → `-TargetW3u` khi có nhiều bản EPLAN) hoặc MSI candidate.
3. Mở EPLAN → ribbon **Tool Oumijia**:
   - **`Kho EDZ`** → **`Cấu hình`** → nhập `Worker URL` + `License key` → **`Kiểm tra`** → **`Lưu`** → **`Tìm kiếm`** → **`Yêu cầu tải`** → **`Tải & nhập EDZ`**.
   - Hoặc **`Nhập EDZ`** / **`Xuất EDZ`** cho file `.edz` có sẵn trên máy.
4. **Chỉ nhập vào Parts Database thử nghiệm** cho tới khi Owner xác nhận.

Chi tiết cài đặt: [docs/INSTALL.md](docs/INSTALL.md) · hướng dẫn dùng: [docs/USER-GUIDE-vi.md](docs/USER-GUIDE-vi.md) · QA test: [HANDOFF-TEST-TOOL (repo cloudflare)](https://github.com/wuwenhou/oumijia-cloudflare/blob/main/docs/HANDOFF-TEST-TOOL.md).

## Build từ source

Yêu cầu: Windows 10/11 x64, .NET SDK 8.0, EPLAN Platform API (bản 2022.0.3 để build Add-in; 2026.0.3 cho `net481`).

```powershell
# Add-in cho EPLAN Electric P8 2022.0.3 (net48) — bắt buộc -p:EplanApi2022=true
dotnet build src/Oumijia.EplanAddIn/Oumijia.EplanAddIn.csproj -c Release `
  -p:EplanApiDir="C:\Program Files\EPLAN\Platform\2022.0.3\Bin" `
  -p:EplanApi2022=true

# Kiểm thử UI component (không cần EPLAN)
dotnet run --project tests/EdzUiSmoke/EdzUiSmoke.csproj -c Release

# MSI candidate cho Electric P8 2022.0.3 (WiX 5.0.2 + WixToolset.UI.wixext)
powershell -ExecutionPolicy Bypass -File installer/Build-Release-Msi.ps1
```

- Build với API 2026: dùng `-p:EplanTargetFramework=net481 -p:EplanApiDir="C:\Program Files\EPLAN\Platform\2026.0.3\Bin"` (chưa UAT lại sau redesign).
- `artifacts/MSI/` trong repo là **preview cũ** (payload 0.7.3); `artifacts/Tool-Oumijia-v0.5.2.zip` cũng là bản lưu trữ. Luôn build lại từ source trước khi cài.
- Integration harness nằm ở repo `oumijia-cloudflare`: `tests/integration/run.mjs` (C# flow + UI check, admin revoke/restore) và `tests/EdzClientSmoke` — **không chạy song song** integration với `worker/tests/e2e.mjs` (cùng ghi/xoá `worker/.dev.vars`).

## Cấu trúc repo

```text
src/Oumijia.EplanAddIn/   ribbon + actions Add-in (net48, x64)
  AddIn.cs                tab Tool Oumijia: Quản lý EDZ (Nhập EDZ, Xuất EDZ, Kho EDZ, Menu bar) + Eplan Cloud native
  Actions/                ImportEdzAction, ExportEdzAction, EdzLibraryAction (34), SelfTestAction, DiagPartsAction, DataPortalAction, ToggleMainMenuAction
src/Oumijia.EplanUi/      UI dùng chung (net48, x64)
  Ui/EdzLibraryForm.cs, EdzLibrarySettingsForm.cs, EdzLibraryApiClient.cs
  Ui/ImportEdzForm.cs, ExportEdzForm.cs, EdzExportOptionsDialog.cs
  Ui/EdzDialogStyle.cs, EdzTheme.cs, EdzPreviewPanel.cs, EdzPreviewImages.cs, EdzSchematicView.cs
  Ui/PartsTreeModel.cs, ImportPartsSupport.cs
src/Oumijia.EdzReader/    đọc metadata/ảnh/macro EDZ cục bộ (SharpCompress)
tools/                    eplan-scripts (register/readreg), install-addin, install-all, script-edition (C# 5)
installer/                MSI per-user cho Electric P8 2022.0.3 (WiX 5.0.2)
tests/EdzUiSmoke/         smoke test UI component headless (net48)
docs/                     thiết kế, build, cài đặt, hướng dẫn, release notes
artifacts/                preview lưu trữ (ZIP v0.5.2, MSI v0.7.3)
.github/workflows/        CI cho nhánh feature (syntax installer + EdzUiSmoke; MSI preview)
```

Repo liên quan: **[`wuwenhou/oumijia-cloudflare`](https://github.com/wuwenhou/oumijia-cloudflare)** (private) — Worker v0.3.1, D1, R2 private, Sync Agent v0.3.0, test harness, RUNBOOK vận hành và HANDOFF QA.

## Tài liệu

| Tài liệu | Nội dung |
|---|---|
| [CHANGELOG.md](CHANGELOG.md) | Lịch sử thay đổi theo version (mới nhất: 0.8.0.9) |
| [docs/DEPLOY-v0.8.0-UI.md](docs/DEPLOY-v0.8.0-UI.md) | Redesign UI v0.8.0: phạm vi, giới hạn preview, quy trình deploy/UAT |
| [docs/PLAN-v0.8.0-UI.md](docs/PLAN-v0.8.0-UI.md) | Kế hoạch/UX đã duyệt cho UI v0.8.0 |
| [docs/SCHEMATIC-PREVIEW-v0.8.5.md](docs/SCHEMATIC-PREVIEW-v0.8.5.md) | Xem trước sơ đồ bằng EPLAN DrawingService |
| [docs/SCHEMATIC-SELECTOR-v0.8.7.md](docs/SCHEMATIC-SELECTOR-v0.8.7.md) | Selector sơ đồ + chẩn đoán `schematic-preview.log` |
| [docs/BUILD.md](docs/BUILD.md) · [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Build, kiến trúc, cơ chế đăng ký add-in |
| [docs/INSTALL.md](docs/INSTALL.md) · [docs/USER-GUIDE-vi.md](docs/USER-GUIDE-vi.md) | Cài đặt & hướng dẫn sử dụng |
| [docs/RELEASING.md](docs/RELEASING.md) · [AGENTS.md](AGENTS.md) | Quy trình phát hành & hướng dẫn cho AI agent/lập trình viên |

## Nguyên tắc & giới hạn

- Chỉ dùng API chính thức của EPLAN (`MDPartsManagement.ImportParts`, `MDPartsDatabase.ExportParts`, `ExportPartsDatabaseItems`, `DrawingService`); không bypass license/captcha/điều khoản, không tự đăng nhập hay lưu credential EPLAN, không có WebView2/PortalHost.
- Không commit dữ liệu hãng thật (EDZ/EMA/ảnh/macro), token, license key hay file cấu hình production vào repo.
- Kho EDZ chỉ trả signed URL R2 ngắn hạn cho license key hợp lệ; Tool kiểm kích thước + SHA-256 trước khi cho nhập.
- Không tái tạo hình học `.ema` độc quyền; preview sơ đồ chỉ dùng macro có thật trong EDZ/EPLAN qua API chính thức.
- Nhập thật vào Parts Database **chưa được test** — chỉ dùng DB thử nghiệm cho tới khi có xác nhận của Owner.

## Đóng góp & AI agents

Đọc [AGENTS.md](AGENTS.md) (một số mục lịch sử vẫn ghi v0.6.0; ưu tiên source + CHANGELOG cho hành vi hiện tại) trước khi sửa code. Mọi thay đổi phải build/kiểm tra và cập nhật CHANGELOG/docs.

## License

[MIT](LICENSE) © 2026 wuwenhou (Oumijia).
