# Focus Backend

API .NET 10 (FastEndpoints, EF Core + PostgreSQL) cho ứng dụng Focus. Tài liệu này chỉ mô tả môi trường local đã kiểm chứng; repo **không** kèm môi trường deploy hay URL công khai.

## Yêu cầu

- .NET 10 SDK (kèm `dotnet ef` khớp phiên bản EF Core).
- Docker Desktop có Docker Compose v2.
- PowerShell 5.1+ (Windows) hoặc shell POSIX cho script tạo tài khoản test.

## 1. Tạo `.env`

Sao chép `.env.example` thành `.env` rồi thay các giá trị giữ chỗ:

| Biến | Ý nghĩa |
|---|---|
| `POSTGRES_PASSWORD` | Mật khẩu PostgreSQL local (bắt buộc). |
| `POSTGRES_PORT` | Cổng Postgres publish ra host, mặc định `55432`. |
| `JWT__KEY` | Khóa ký JWT cho stack Docker, tối thiểu 32 byte (bắt buộc khi chạy profile `api`, không cần cho bước chỉ dựng Postgres). |
| `JWT__ISSUER`, `JWT__AUDIENCE`, `JWT__ACCESSMINUTES`, `JWT__REFRESHDAYS` | Cấu hình JWT, có giá trị mặc định. |
| `API_BIND`, `API_PORT` | Địa chỉ/cổng publish API của compose, mặc định `0.0.0.0:8080`. |

`.env` nằm trong `.gitignore`; không commit file này hay bất kỳ khóa thật nào.

## 2. Dựng PostgreSQL (mặc định)

```powershell
docker compose up -d
```

Lệnh mặc định chỉ dựng `postgres` tại `127.0.0.1:${POSTGRES_PORT}` (mặc định `55432`). Service `api` nằm dưới profile `api` nên không tự chạy. Bước này chỉ cần `POSTGRES_PASSWORD`; `JWT__KEY` chỉ bắt buộc khi chạy profile `api`.

## 3. Chạy migration

Migration **không** tự chạy khi API khởi động. Chạy một lần từ máy dev, trỏ vào Postgres compose:

```powershell
$env:ConnectionStrings__FocusDb = "Host=127.0.0.1;Port=55432;Database=focus;Username=focus;Password=<POSTGRES_PASSWORD trong .env>"
dotnet ef database update --project Sources/Infrastructure --startup-project Sources/WebApis
```

Nếu đổi `POSTGRES_PORT` trong `.env`, sửa `Port=...` cho khớp.

## 4. Chạy API

Có hai luồng độc lập và dùng **cổng khác nhau**. Chọn một luồng rồi giữ đúng cổng đó cho các lệnh ở mục 5 và 6.

### Cách A — `dotnet run` trên máy dev (cổng 5246)

```powershell
$env:ConnectionStrings__FocusDb = "Host=127.0.0.1;Port=55432;Database=focus;Username=focus;Password=<POSTGRES_PASSWORD>"
$env:Jwt__Key = "<chuỗi tối thiểu 32 byte>"
$env:Jwt__Issuer = "Focus"; $env:Jwt__Audience = "Focus.App"
$env:Jwt__AccessMinutes = "30"; $env:Jwt__RefreshDays = "30"
dotnet run --project Sources/WebApis
```

Theo `launchSettings.json`, profile mặc định `http` lắng nghe `http://focus-be.dev.localhost:5246`; từ máy dev gọi `http://localhost:5246` cũng tới API.

### Cách B — compose (cổng `API_PORT`, mặc định 8080)

```powershell
docker compose --profile api up -d --build
```

API ở `http://localhost:<API_PORT>` (mặc định `8080`). Container lấy `ConnectionStrings__FocusDb` và `Jwt__*` từ `.env`. `JWT__KEY` bắt buộc cho luồng này: thiếu khóa thì container `api` dừng ngay khi khởi động với lỗi `Jwt:Key must contain at least 32 bytes.`; riêng Postgres vẫn dựng được mà không cần `JWT__KEY`.

Ghi chú bind: compose publish `${API_BIND:-0.0.0.0}:${API_PORT:-8080}:8080`. Mặc định `0.0.0.0` để thiết bị thật trong LAN gọi được; đổi `API_BIND=127.0.0.1` nếu chỉ dùng simulator/emulator. Khi chạy `dotnet run` (Cách A), Kestrel chỉ bind loopback nên Android emulator/thiết bị thật cần chạy API bind `0.0.0.0` (ví dụ `dotnet run --project Sources/WebApis --urls http://0.0.0.0:5246`) hoặc dùng compose.

## 5. Tạo tài khoản test

Email/mật khẩu lấy từ tham số hoặc biến môi trường; script không in mật khẩu và không ghi file. Chạy lại an toàn: email đã tồn tại (HTTP 409) được báo là "đã tồn tại". Script mặc định gọi `http://localhost:5246` (Cách A); đặt `FOCUS_API_URL` khi dùng Cách B.

Cách A — `dotnet run` (cổng 5246):

```powershell
$env:FOCUS_API_URL = "http://localhost:5246"
$env:FOCUS_TEST_EMAIL = "dev@example.com"
$env:FOCUS_TEST_PASSWORD = "<mật khẩu test, 12-128 ký tự>"
./scripts/dev-register.ps1
```

Cách B — compose (cổng `API_PORT`, mặc định 8080):

```powershell
$env:FOCUS_API_URL = "http://localhost:8080"   # đổi theo API_PORT trong .env
$env:FOCUS_TEST_EMAIL = "dev@example.com"
$env:FOCUS_TEST_PASSWORD = "<mật khẩu test, 12-128 ký tự>"
./scripts/dev-register.ps1
```

Bản shell dùng cùng biến môi trường:

```sh
FOCUS_API_URL=http://localhost:5246 FOCUS_TEST_EMAIL=dev@example.com FOCUS_TEST_PASSWORD='<mật khẩu test>' sh ./scripts/dev-register.sh
```

## 6. Gọi thử

```powershell
# Cách A — dotnet run (cổng 5246). Cách B — compose: đổi thành http://localhost:8080
$api = "http://localhost:5246"

Invoke-RestMethod "$api/health"

$body = @{ email = "dev@example.com"; password = "<mật khẩu test>" } | ConvertTo-Json
Invoke-RestMethod -Method Post -Uri "$api/auth/login" -ContentType "application/json" -Body $body
```

`/health` trả `200 {"status":"healthy"}` khi kết nối DB được, `503` khi không.

## Base URL cho FE

| Nền tảng | Base URL | Ghi chú |
|---|---|---|
| iOS simulator | `http://localhost:<cổng>` | Simulator dùng chung mạng máy host. |
| Android emulator | `http://10.0.2.2:<cổng>` | `10.0.2.2` trỏ về máy host. |
| Thiết bị thật | `http://<IP-LAN>:<cổng>` | API phải bind `0.0.0.0` và mở firewall cổng đó. |
| Expo web | API base URL như trên | Origin của web phải nằm trong `Cors:AllowedOrigins`. |

`appsettings.Development.json` cho phép `http://localhost:8081` và `http://127.0.0.1:8081` (cổng mặc định của Expo dev server, gồm Expo web). Production không cấu hình origin nên CORS tắt.

HTTP cleartext (không TLS) trên Android/iOS cần cấu hình phía ứng dụng FE; việc này thuộc repo FE và không được thay đổi trong repo này.

## Rate limit và lỗi thường gặp

- Các endpoint `/auth/*` giới hạn **30 request/phút/IP**. Vượt quá trả `429`; chờ khoảng một phút rồi thử lại.
- `400`: dữ liệu không hợp lệ (ví dụ mật khẩu ngoài 12-128 ký tự).
- `401`: sai email/mật khẩu hoặc token hết hạn.
- `409` khi đăng ký: email đã tồn tại.
- `503` ở `/health`: PostgreSQL chưa sẵn sàng hoặc sai chuỗi kết nối.
- Expo web báo lỗi CORS: kiểm tra origin trong `Cors:AllowedOrigins` và đang chạy đúng cổng `8081`.
- API không kết nối được DB trong Docker: kiểm tra `POSTGRES_PASSWORD` trong `.env` và chờ `postgres` healthy.

## Kiểm tra nhanh cấu hình

```powershell
docker compose config                 # chỉ postgres, không cần JWT__KEY
docker compose --profile api config   # postgres + api (JWT__KEY chỉ cần khi chạy api)
```
