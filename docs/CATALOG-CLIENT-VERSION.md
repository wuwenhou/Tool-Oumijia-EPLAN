# Catalog client version

> Trạng thái: cơ chế đã được giới thiệu. Tool release hiện tại (`0.7.3`) là
> **`NOT_ENABLED` / `UNASSIGNED`** và **không** phải catalog client được hỗ trợ.
> Milestone này **không** thêm HTTP/backend integration.

## 1. Ba khái niệm version tách biệt

| Khái niệm | Giá trị hiện tại | Nguồn | Dùng cho |
|---|---|---|---|
| **Tool product version** | `0.7.3` | `<Version>` trong 3 file `.csproj` | installer, release notes, changelog |
| **DLL assembly/file version** | `0.7.3.0` | MSBuild sinh từ `<Version>` (không khai báo tay) | định danh assembly/file |
| **Catalog client version** | `UNASSIGNED` | `CatalogClientVersion.props` + `AssemblyMetadata` | giao thức/capability với EDZ Library Backend |

Catalog client version **độc lập** với product version. Một Tool `0.8.x` có thể dùng catalog protocol
`1.x`, hoặc Tool `0.8.1` chỉ sửa lỗi nhưng giữ nguyên capability. Không được suy catalog client version
từ `<Version>`, từ tên file DLL hay từ EPLAN version.

## 2. Canonical grammar

```text
MAJOR.MINOR.PATCH.BUILD
```

- Đúng **4** thành phần, phân cách bằng dấu chấm.
- Chỉ ASCII digit `0-9`.
- Mỗi thành phần trong khoảng `0..2147483647` (`Int32`).
- Không leading zero trừ giá trị `0` (`0` hợp lệ, `01` không).
- Từ chối dấu `+`/`-`, khoảng trắng, thành phần rỗng, số thành phần sai, chữ cái, chữ số Unicode
  (ví dụ `١`, `１`) và overflow.
- **Parse trước khi compare**; compare tuple số nguyên, **không bao giờ** compare chuỗi.
- Input sai **fail closed** — không bao giờ được coi là "mới nhất" hay "tương thích".

Không dựa vào `System.Version.TryParse` một mình: nó chấp nhận 2–4 thành phần, chuẩn hoá leading zero
và ném exception khác nhau cho input xấu. Parser của Tool tự kiểm tra grammar trước.

## 3. Parser

- Source: `src/Oumijia.EdzReader/Catalog/CatalogClientVersion.cs`.
- Kiểu: `Oumijia.EdzReader.Catalog.CatalogClientVersion` (immutable `Major/Minor/Patch/Build`).
- API: `TryParse(string, out CatalogClientVersion)`,
  `TryParse(string, out CatalogClientVersion, out CatalogClientVersionError)`,
  `Parse(string)` (ném `FormatException`), `Compare(string, string)`, `CompareTo`, `Equals`, operators.
- Lỗi trả về enum ổn định: `NullInput`, `Empty`, `ComponentCount`, `EmptyComponent`, `NonNumeric`,
  `InvalidCharacter`, `NonAsciiDigit`, `LeadingZero`, `ComponentOverflow`.
- `TryParse` thất bại luôn trả `version = null`; không có giá trị mặc định.

## 4. Cơ chế metadata build/release

File: `CatalogClientVersion.props` (import bởi `src/Oumijia.EdzReader/Oumijia.EdzReader.csproj`).

```powershell
# Mặc định: UNASSIGNED / NOT_ENABLED
dotnet build src/Oumijia.EdzReader/Oumijia.EdzReader.csproj -c Release

# Release tương lai được owner duyệt: cấp giá trị tường minh
dotnet build src/Oumijia.EdzReader/Oumijia.EdzReader.csproj -c Release -p:CatalogClientVersion=1.2.0.0
```

- Giá trị được **validate lúc build** khi được cấp: canonical regex (4 thành phần ASCII, không leading zero)
  và từng thành phần `<= 2147483647`. Build fail nếu sai.
- Giá trị được nhúng bằng `AssemblyMetadata`, **không** dùng `AssemblyVersion`/`AssemblyFileVersion`:
  - `Oumijia.CatalogClientVersion` = `UNASSIGNED` hoặc giá trị canonical;
  - `Oumijia.CatalogClientVersionEnabled` = `false`/`true`;
  - `Oumijia.ToolProductVersion` = bản sao chỉ-đọc của `<Version>` để đối chiếu, không ảnh hưởng mapping.
- Runtime đọc qua `Oumijia.EdzReader.Catalog.CatalogClientVersionConfiguration`:
  - `IsAssigned` chỉ `true` khi có giá trị **và** parse hợp lệ;
  - `TryGetAssigned(out version)` trả `false` + `null` khi unassigned hoặc invalid;
  - `Describe()` trả `NOT_ENABLED (UNASSIGNED) - Tool 0.7.3 is not a supported catalog client.`
- **Không** dùng `0.0.0.0` làm giá trị giả; `0.0.0.0` chỉ là một version hợp lệ về grammar,
  không mang nghĩa "chưa gán".

## 5. Xử lý khi thiếu / unassigned

- Tool hiện tại: `CatalogClientVersion = UNASSIGNED`, `IsAssigned = false`.
- Không gửi catalog client version trong request nào (hiện chưa có backend integration).
- Khi integration được thêm sau này: thiếu/unassigned phải **fail closed** (không gọi API catalog,
  hoặc hiển thị "chưa hỗ trợ"), không được fallback sang version mới nhất hay mặc định `0.0.0.0`.
- Không đăng ký Tool `0.7.3` như supported catalog client.

## 6. Supported-client matrix

Backend repository sở hữu manifest supported-client/schema policy. Windows:

- dùng đúng grammar và comparison semantics này;
- hiểu numeric order **không** xác lập major/schema compatibility;
- khi integration được giới thiệu, phải từ chối tổ hợp unsupported/unknown;
- **không** ship bản sao allowlist production của Backend trong Tool.

Không có catalog client entry nào đang được hỗ trợ cho release hiện tại.

## 7. Quy trình review cho release tương lai

1. Backend công bố supported-client/schema matrix (server-side source of truth).
2. Owner phê duyệt mapping Tool release → catalog client version; ghi lý do capability.
3. PR release đặt `CatalogClientVersion` tường minh trong pipeline/props, cập nhật bảng mapping
   trong tài liệu này và chạy test fixture.
4. Backend xác nhận giá trị nằm trong matrix; chỉ sau đó mới đăng ký client.
5. Không suy tự động từ `<Version>`; không đổi `AssemblyVersion` chỉ để mang catalog version.

## 8. Shared cross-platform fixture

- Path: `tests/fixtures/catalog_client_version_fixtures.v1.json`.
- Nguồn: Backend repository `wuwenhou/oumijia-edz-python`, commit
  `d749757b4ad014dea52f45f7e26fa29967761639`, cùng path. File được copy **byte-for-byte**,
  không dựng lại hay chỉnh tay.
- SHA-256: `0b92bf64bba69e6c00c1e4600010981c4d4410fe9cb9dbc86cc044e8848be9da`
  (2 842 bytes, UTF-8 no BOM, LF, one trailing newline).
- `.gitattributes` có rule `tests/fixtures/*.json text eol=lf` để checkout trên Windows
  (`core.autocrlf=true`) không đổi LF thành CRLF.
- File này phải **byte-identical** với bản của Backend agent tại cùng path. Coordinator kiểm tra
  byte-for-byte sau khi cả hai branch sẵn sàng; Windows không tự đoán giá trị của Backend.

## 9. Test

```powershell
dotnet build tests/Oumijia.EdzReader.Tests/Oumijia.EdzReader.Tests.csproj -c Release
tests/Oumijia.EdzReader.Tests/bin/Release/net48/Oumijia.EdzReader.Tests.exe
```

Harness đọc chính fixture trên (copy cạnh exe) và kiểm tra: mọi valid/invalid case + failure category,
mọi comparison, regression `0.10.0.0 > 0.8.0.8`, leading zero, component count, whitespace,
Unicode digit, overflow, hash/idempotence, và metadata `UNASSIGNED` cho `0.7.3`.

## 10. Không thuộc milestone này

- Không HTTP client, không gọi Backend, không snapshot/delta/download thật.
- Không D1/R2/Cloudflare resource, không License Server, không production migration.
- Không thay đổi installer/MSI/release output.
