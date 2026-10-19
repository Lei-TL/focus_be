# Contracts — OpenAPI cho FE codegen

`openapi.json` là schema OpenAPI do BE sinh ra từ source (FastEndpoints),
là nguồn sự thật để FE sinh type bằng `openapi-typescript`. File tái tạo
được bằng một lệnh, có test chặn lệch (`SessionOpenApiTests`).

## Tái tạo schema (một lệnh, từ thư mục repo)

```powershell
$env:ConnectionStrings__FocusDb="Host=127.0.0.1;Port=1;Database=focus_export;Username=focus;Password=export-only;Timeout=2"
$env:Jwt__Key="export-only-fake-key-32-bytes-minimum-change-me!!"
$env:Jwt__Issuer="Focus"
$env:Jwt__Audience="Focus.App"
$env:Jwt__AccessMinutes="30"
$env:Jwt__RefreshDays="30"
dotnet run --project Sources/WebApis -- --export-openapi
```

Lệnh build app với cấu hình giả (không mở kết nối DB, không chạy request nào),
sinh schema qua `IOpenApiDocumentGenerator` (cùng document đang phục vụ ở
`/swagger/v1/swagger.json` khi môi trường không phải Production), chuẩn hóa rồi
ghi đè `contracts/openapi.json` và thoát.

## Tính ổn định

- `info.title` = `Focus API`; `info.version` đọc từ `<Version>` trong
  `Sources/WebApis/WebApis.csproj` (không hash commit/timestamp).
- Output được chuẩn hóa: key object sắp xếp ordinal (đệ quy), indent 2 spaces,
  line ending LF, một newline cuối file. Cùng source luôn ra cùng bytes
  (đã kiểm chứng chạy 2 lần trùng SHA256).
- Security: scheme `JWTBearerAuth` (HTTP Bearer JWT). Mọi operation yêu cầu
  Bearer, trừ `POST /auth/register`, `POST /auth/login`, `POST /auth/refresh`
  và `GET /health`.
- `/health` là minimal API nên ApiExplorer không thấy; schema của nó
  (GET, 200/503, `{status}`) do `HealthEndpointDocumentProcessor` bổ sung,
  khớp mapping trong `WebApplicationExtensions`.

## Quy tắc cập nhật

Đổi endpoint/DTO/response mà quên tái tạo file thì test
`Committed_schema_matches_in_memory_generation` đỏ. Chạy lại lệnh trên rồi
commit file mới cùng source.
