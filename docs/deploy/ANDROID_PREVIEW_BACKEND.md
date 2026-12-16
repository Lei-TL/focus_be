# Chạy backend riêng cho APK Android thử nghiệm

**Phương án A** dùng một máy Windows phát triển và PostgreSQL 17 thử nghiệm, không triển khai ra Internet. Không dùng cơ sở dữ liệu đang có, `.env`, user-secrets, bản sao lưu demo hay tài khoản thật. API và PostgreSQL chỉ nghe trên `127.0.0.1`. Nếu cần thử APK từ xa, dùng phương án B (staging HTTPS Render Singapore) bên dưới.

## 1. Kiểm tra trước

- Mở PowerShell 7 từ thư mục gốc **Focus_Be**. Dùng SDK build được target `net10.0` và cài **ASP.NET Core Runtime 10**; xem bằng `dotnet --list-sdks` và `dotnet --list-runtimes`. Công cụ migration chốt trong `.config/dotnet-tools.json`: `dotnet-ef` **10.0.9**, khớp package EF Core.
- Docker Desktop phải đang chạy Linux containers trên **máy này**. Không đổi Docker context toàn cục. Chọn context local trên Windows (ví dụ `desktop-linux`); nếu daemon không trả lời thì **dừng ngay bước này**. Chỉ dùng image `postgres:17` có sẵn; nếu thiếu thì người vận hành có thể tải image đã duyệt riêng, không dùng database khác thay thế.
- Ví dụ dùng DB port **55439**, API port **54951**. Không dùng nếu một trong hai đã có dịch vụ lắng nghe. Nếu đổi cổng API, phải đổi cùng giá trị ở bản APK và ADB (hoặc build lại APK nếu URL được đóng vào bản build).

```powershell
$ErrorActionPreference = 'Stop'
$ctx = 'desktop-linux'
$engine = docker context inspect $ctx --format '{{.Endpoints.docker.Host}}'
if ($LASTEXITCODE -ne 0 -or $engine -notmatch '^npipe:////\./pipe/(docker_engine|dockerDesktopLinuxEngine)$') {
    throw 'Context phải trỏ tới Docker Desktop local qua named pipe.'
}
$os = docker --context $ctx info --format '{{.OSType}}'
if ($LASTEXITCODE -ne 0 -or $os -ne 'linux') { throw 'Docker Desktop Linux chưa sẵn sàng.' }
docker --context $ctx image inspect postgres:17 *> $null
if ($LASTEXITCODE -ne 0) { throw 'Chưa có image postgres:17 local.' }
$dbPort = 55439
$apiPort = 54951
if (Get-NetTCPConnection -State Listen -LocalPort $dbPort,$apiPort -ErrorAction SilentlyContinue) {
    throw 'Cổng preview đã được dùng; dừng và chọn cổng riêng.'
}
```

## 2. Tạo PostgreSQL trống, chạy migration

Tiếp tục trong **cùng PowerShell**, không dùng compose có sẵn. Tên DB và mật khẩu mới được sinh cho lần chạy này. Tài khoản Postgres do image khởi tạo chỉ dùng trong container cô lập này; không tái sử dụng cấu hình cho máy chủ staging công khai.

```powershell
$run = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$pg = "focus-android-preview-$run"
$db = "focus_android_preview_$run"
$pgPass = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:POSTGRES_USER = 'focus_preview'
$env:POSTGRES_DB = $db
$env:POSTGRES_PASSWORD = $pgPass

docker --context $ctx run --detach --rm --pull=never --name $pg `
    --label 'com.focus.scope=android-preview' `
    --publish "127.0.0.1:${dbPort}:5432" `
    --env POSTGRES_USER --env POSTGRES_DB --env POSTGRES_PASSWORD `
    --health-cmd 'pg_isready -q -h 127.0.0.1 -U focus_preview -d "$POSTGRES_DB"' --health-interval 2s --health-retries 25 `
    postgres:17
if ($LASTEXITCODE -ne 0) { throw 'Không tạo được PostgreSQL preview.' }
Remove-Item Env:POSTGRES_PASSWORD,Env:POSTGRES_USER,Env:POSTGRES_DB

$ready = $false
for ($i = 0; $i -lt 30; $i++) {
    $state = docker --context $ctx inspect --format '{{.State.Health.Status}}' $pg
    if ($LASTEXITCODE -ne 0) { throw 'Mất container PostgreSQL preview.' }
    if ($state -eq 'healthy') { $ready = $true; break }
    Start-Sleep -Seconds 2
}
if (-not $ready) { throw 'PostgreSQL preview không sẵn sàng; không chạy migration.' }

$env:DOTNET_ENVIRONMENT = 'Production'
$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:ConnectionStrings__FocusDb = "Host=127.0.0.1;Port=$dbPort;Database=$db;Username=focus_preview;Password=$pgPass;Timeout=5"
$env:Jwt__Key = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:Jwt__Issuer = "focus-android-preview-$run"
$env:Jwt__Audience = 'focus-android-preview'
$env:Jwt__AccessMinutes = '15'
$env:Jwt__RefreshDays = '1'
$env:SessionTimeout__Enabled = 'true'

# Khi cần restore, dùng feed NuGet đã được phép; nếu không có feed/cache, dừng.
dotnet tool restore
if ($LASTEXITCODE -ne 0) { throw 'Không restore được dotnet-ef 10.0.9.' }
dotnet tool run dotnet-ef database update --project Sources/Infrastructure --startup-project Sources/WebApis --configuration Release
if ($LASTEXITCODE -ne 0) { throw 'Migration thất bại; không khởi động hoặc chia sẻ APK như thể đã có backend.' }
```

`database update` áp dụng chuỗi migration đã có. Không tạo migration mới, không dùng `EnsureCreated` hay import seed data. Khi API chạy, hosted service tự khởi tạo **cấu hình điểm mặc định** trong DB preview đã migrate; không sinh tài khoản hay công việc demo. Tắt Swagger bằng môi trường `Production` không có nghĩa một máy local đã được triển khai production.

## 3. Publish, chạy và smoke test

Chạy trong cùng PowerShell để tiến trình con thừa kế đúng các biến preview vừa thiết lập. Chỉ tạo output/log trong `.codex_tmp` (đã ignore), không ghi thông tin đăng nhập vào log hoặc Git.

```powershell
$out = Join-Path (Get-Location) ".codex_tmp/android-preview-$run"
$publish = Join-Path $out 'api'
New-Item -Path $out -ItemType Directory | Out-Null
dotnet publish Sources/WebApis/WebApis.csproj -c Release --output $publish
if ($LASTEXITCODE -ne 0) { throw 'Publish API thất bại.' }

$base = "http://127.0.0.1:$apiPort"
$env:ASPNETCORE_URLS = $base
$api = Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList 'WebApis.dll' `
    -WorkingDirectory $publish -WindowStyle Hidden -PassThru `
    -RedirectStandardOutput (Join-Path $out 'app.stdout.log') `
    -RedirectStandardError (Join-Path $out 'app.stderr.log')

$healthy = $false
for ($i = 0; $i -lt 25; $i++) {
    if ($api.HasExited) { throw 'API thoát; xem log cục bộ trước khi thử lại.' }
    try {
        $health = Invoke-RestMethod -Uri "$base/health" -TimeoutSec 3
        if ($health.status -eq 'healthy') { $healthy = $true; break }
    } catch {}
    Start-Sleep -Seconds 1
}
if (-not $healthy) { throw 'Chưa có GET /health 200 {"status":"healthy"}.' }
```

`/health` chỉ chứng minh API kết nối được PostgreSQL, không chứng minh schema hoặc đăng nhập đã sử dụng được. Tạo một tài khoản **giả, chỉ trong DB mới**, chạy register/login/me và ghi một công việc giả để APK có chỗ bắt đầu phiên. Không in token hoặc mật khẩu:

```powershell
$email = "android-preview-$run@example.invalid"
$password = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(16))
$credentials = @{ email = $email; password = $password }
$registered = Invoke-RestMethod -Method Post -Uri "$base/auth/register" -ContentType 'application/json' `
    -Body ($credentials + @{ displayName = 'Focus Android Preview'; defaultSessionMinutes = 25; timeZoneId = 'Asia/Ho_Chi_Minh' } | ConvertTo-Json -Compress)
$tokens = Invoke-RestMethod -Method Post -Uri "$base/auth/login" -ContentType 'application/json' `
    -Body ($credentials | ConvertTo-Json -Compress)
if ([string]::IsNullOrWhiteSpace($tokens.accessToken)) { throw 'Login không trả access token.' }
$headers = @{ Authorization = "Bearer $($tokens.accessToken)" }
$me = Invoke-RestMethod -Uri "$base/auth/me" -Headers $headers
if (-not $registered.id -or $me.id -ne $registered.id -or $me.email -ne $email) { throw 'Sai tài khoản smoke test.' }
$work = Invoke-RestMethod -Method Post -Uri "$base/work-items" -Headers $headers -ContentType 'application/json' `
    -Body (@{ title = 'Việc giả để thử APK'; type = 'Coding'; complexity = 'S'; userEstimateMinutes = 25 } | ConvertTo-Json -Compress)
if (-not $work.id) { throw 'Không tạo được công việc giả.' }
Write-Host 'Preview: health, register, login, me và tạo việc đều đạt.'
```

Dùng tài khoản giả vừa tạo trong APK, hoặc đăng ký tài khoản thử khác ngay trên APK. Sau khi cài: mở việc giả, bắt đầu phiên, tạm dừng/tiếp tục, kết thúc, mở chi tiết và Vườn. Nếu muốn kiểm tra đóng góp thật, có ít nhất một heartbeat và đủ 5 phút hoạt động trước khi hoàn tất; phiên ngắn vẫn có thể kiểm tra luồng, nhưng không mặc định được điểm. Không dùng phiên demo cũ để suy ra staging chạy được.

## 4. Nối APK bằng loopback, không mở port

| Thiết bị | URL build của APK (`EXPO_PUBLIC_API_URL`) | Điều kiện |
|---|---|---|
| Android Emulator chuẩn của Android Studio trên cùng máy | `http://10.0.2.2:54951` | Alias emulator tới loopback host. |
| Điện thoại test cắm USB, USB debugging đã được người kiểm thử cho phép | `http://127.0.0.1:54951` | `adb -s <SERIAL> reverse tcp:54951 tcp:54951`; xác nhận bằng `adb -s <SERIAL> reverse --list`. |

`127.0.0.1` trên điện thoại không phải máy Windows nếu chưa reverse. Bản APK cài trên máy khác hoặc không có USB reverse **chưa có backend truy cập từ xa**. Bản preview HTTP phải được xác nhận cho phép cleartext **chỉ trong bản test**; không sửa manifest/cleartext của bản phát hành và không chuyển sang bind LAN hoặc bật firewall để lách lỗi. Nếu người kiểm thử cần dùng từ xa, cần một backend staging HTTPS cùng PostgreSQL riêng được duyệt; không dùng URL localhost hay dữ liệu trên máy này. JWT signing key và mật khẩu Postgres không bao giờ đưa vào APK.

## 5. Dọn đúng tài nguyên preview

Gỡ reverse sau khi thử (`adb -s <SERIAL> reverse --remove tcp:54951`, nếu có tạo). Dừng đúng tiến trình API và container vừa tạo; container có `--rm` nên stop sẽ dọn container và volume vô danh đi kèm. Toàn bộ dữ liệu giả nằm trong container và sẽ mất. Không chạy `docker compose down -v`, `docker system prune` hay dừng tiến trình khác.

```powershell
if ($api -and -not $api.HasExited) { Stop-Process -InputObject $api }
$owned = docker --context $ctx ps --filter "name=$pg" --filter 'label=com.focus.scope=android-preview' --format '{{.Names}}'
if ($LASTEXITCODE -eq 0 -and $owned -eq $pg) { docker --context $ctx stop $pg }
Remove-Item Env:ConnectionStrings__FocusDb,Env:Jwt__Key,Env:Jwt__Issuer,Env:Jwt__Audience,Env:Jwt__AccessMinutes,Env:Jwt__RefreshDays,Env:SessionTimeout__Enabled,Env:ASPNETCORE_URLS,Env:DOTNET_ENVIRONMENT,Env:ASPNETCORE_ENVIRONMENT -ErrorAction SilentlyContinue
Remove-Variable pgPass,password,credentials,headers,tokens -ErrorAction SilentlyContinue
```

**Chốt nghiệm thu:** chỉ đánh dấu backend sẵn sàng nếu PostgreSQL preview healthy, migration thành công, API loopback trả health 200 và smoke test trên thành công. Chỉ đánh dấu APK kết nối được nếu app trên emulator/điện thoại gọi được backend; build/publish và kiểm thử mock không thay cho bước này.


## Phương án B: staging Render Singapore dùng từ xa

Thực hiện khi chủ repo đã duyệt workspace Render, nhánh GitHub, chi phí dự kiến và muốn tạo **tài nguyên staging mới**. Không dùng dữ liệu tập trung thật, không mở DB đang lưu dữ liệu, không đặt tài khoản thật vào file/API mẫu.

### B1. Tạo PostgreSQL và migrate trước lần deploy đầu

1. Render Dashboard → **New → Postgres**. Tên dịch vụ `focus-android-staging-db`, tên database `focus_android_staging`, PostgreSQL **17**, vùng **Singapore**, cùng workspace với API. Không cấp persistent disk cho Web Service; dữ liệu nằm trong Render Postgres. Chọn dung lượng theo tải thử. Gói DB trả phí có khôi phục theo thời điểm và backup logic, nên dùng nếu cần giữ dữ liệu. DB Free hết hạn sau 30 ngày và không có backup logic do Render tạo. Chỉ dùng Free nếu dữ liệu giả có thể bỏ. [Vùng](https://render.com/docs/regions) · [Kết nối Postgres](https://render.com/docs/postgresql-creating-connecting) · [Backup và khôi phục](https://render.com/docs/postgresql-backups) · [Giới hạn Free](https://render.com/docs/free)
2. Trong **Networking** của DB, bỏ rule mở mọi IP (`0.0.0.0/0`). Để chạy migration ban đầu từ một máy vận hành đáng tin, chỉ thêm IP ra Internet của chính máy đó với CIDR `/32` (hoặc `/128` với IPv6) trong thời gian cần thiết. Khi không thể xác định và giới hạn runner, **dừng**, không mở toàn Internet. Sau khi migration chạy xong, gỡ rule tạm để danh sách truy cập ngoài rỗng. Máy chủ Render cùng workspace/vùng vẫn kết nối nội bộ bình thường. [Cấu hình danh sách IP](https://render.com/docs/blueprint-spec#inbound-ip-rules)
3. Chọn SQL được sinh từ **cùng commit backend** sẽ deploy. Có thể tái tạo bằng EF đã pin sau khi package/tool local được restore. Dùng shell riêng và cấu hình giả, chưa nạp thông tin DB staging hoặc production. Chỉ sinh file, không chạy update trong block này:

```powershell
$env:DOTNET_ENVIRONMENT = 'Production'
$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:ConnectionStrings__FocusDb = 'Host=127.0.0.1;Port=1;Database=focus_ddl_only_offline;Username=offline;Password=offline;Timeout=1'
$env:Jwt__Key = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:Jwt__Issuer = 'focus-offline-ddl'
$env:Jwt__Audience = 'focus-offline-ddl'
$env:Jwt__AccessMinutes = '15'
$env:Jwt__RefreshDays = '1'
$env:SessionTimeout__Enabled = 'false'
$sqlPath = ".codex_tmp/render-staging-migrations-$(git rev-parse --short HEAD)-$([Guid]::NewGuid().ToString('N').Substring(0,8)).sql"
dotnet tool run dotnet-ef migrations script --idempotent --project Sources/Infrastructure --startup-project Sources/WebApis --configuration Release --output $sqlPath
if ($LASTEXITCODE -ne 0) { throw 'Không sinh được SQL migration.' }
Get-FileHash -Algorithm SHA256 -LiteralPath $sqlPath
```

4. Trên runner có client PostgreSQL được cấp phép (trên Windows, có thể gọi `psql.exe` bằng đường dẫn cài đặt nếu chưa có trong PATH), dùng **External Hostname đầy đủ** và user từ Info page của đúng database staging vừa tạo. Giữ mật khẩu ngoài lệnh, ngoài Git và ngoài lịch sử chat; `-W` sẽ hỏi trực tiếp. Chạy script với `ON_ERROR_STOP=1`, sau đó xem migration history. Nên tạo backup logic trước khi áp dụng migration mới nếu DB staging đã có dữ liệu cần giữ.

```powershell
$sql = (Resolve-Path -LiteralPath (Read-Host 'Đường dẫn file SQL của đúng commit đã duyệt')).Path
$externalHost = Read-Host 'External Hostname của focus-android-staging-db từ Render'
$stagingUser = Read-Host 'User của đúng DB Render staging'
if ((Read-Host 'Đã đối chiếu database mới? Gõ focus_android_staging để tiếp tục') -ne 'focus_android_staging') {
    throw 'Chưa xác minh đúng DB staging.'
}
$env:PGSSLMODE = 'require'
psql -X -W --host $externalHost --port 5432 --username $stagingUser --dbname focus_android_staging `
    --set=ON_ERROR_STOP=1 --file $sql
if ($LASTEXITCODE -ne 0) { throw 'Migration lỗi; dừng deploy và giữ log không có mật khẩu.' }
$historyQuery = @'
SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";
'@
$historyQuery | psql -X -W --host $externalHost --port 5432 --username $stagingUser --dbname focus_android_staging --set=ON_ERROR_STOP=1
if ($LASTEXITCODE -ne 0) { throw 'Không xác minh được migration history.' }
Remove-Item Env:PGSSLMODE
```

EF sinh SQL idempotent dựa vào bảng history, không có nghĩa an toàn khi chạy nhầm database. Chỉ áp dụng vào staging mới hoặc staging đã có backup và được duyệt. Staging phải có toàn bộ migration của đúng commit. Đã đối chiếu SQL offline với **11** file migration trong Git; marker cuối là `20261213153930_SessionNotes`, ngay sau `20261213151947_SessionScoringEvidence`. Đã áp lại SQL thành công trên PostgreSQL 18.4 thử nghiệm cục bộ, chưa áp vào database staging Render hoặc production. Nếu cần không cho DB mở external dù chỉ tạm thời, phải có runner ở cùng vùng/workspace mang sẵn SQL và `psql`; image API hiện tại không phải runner migration.

### B2. Tạo Render Web Service

Dashboard → **New → Web Service → Git Provider → repo Focus_Be**. Chọn revision/nhánh đã duyệt trong GitHub (code hiện nằm trên nhánh `m4/scoring`, không chọn `main` theo mặc định). Tắt auto-deploy lúc đầu để migrate có trật tự. Nội dung thư mục `Sources` đang khớp [commit backend 0b858c5](https://github.com/Lei-TL/focus_be/commit/0b858c5642583c2e4afeca943cac4ae080baf299) đã có trên GitHub; có thể chọn build đúng commit đó mà không cần push thay đổi tài liệu cục bộ. Sau khi B1 xong, tạo dịch vụ với cấu hình này:

| Render | Giá trị |
|---|---|
| Service / Region / Language | Public Web Service `focus-android-staging-api`, **Singapore**, **Docker** |
| Root Directory | Bỏ trống (gốc repo). |
| Dockerfile Path | `./Sources/WebApis/Dockerfile` |
| Docker Build Context | `./Sources`; Dockerfile có `COPY Domain/…`, `COPY Application/…`, v.v. Nếu UI bắt dùng Root Directory, cấu hình tương đương là `Sources` + Dockerfile `./WebApis/Dockerfile` + context `.`. |
| Docker Command và Pre-deploy Command | Bỏ trống để dùng ENTRYPOINT `dotnet WebApis.dll`. Migration đã chạy riêng. |
| Health Check Path | `/health` |
| Storage | Không gắn disk cho Web Service; dùng Render Postgres mới. |

[Docker trên Render](https://render.com/docs/docker) · [Dockerfile và context tương đối với root](https://render.com/docs/blueprint-spec#docker) · [Port và HTTPS](https://render.com/docs/web-services#port-binding) · [Health checks](https://render.com/docs/health-checks)

Biến môi trường trong Dashboard:

| Tên | Giá trị |
|---|---|
| `PORT` | `8080` |
| `ASPNETCORE_URLS` | `http://0.0.0.0:8080` bên trong container; Render cấp và kết thúc TLS bên ngoài. |
| `DOTNET_ENVIRONMENT`, `ASPNETCORE_ENVIRONMENT` | Cả hai là `Production` để không bật Swagger; đây vẫn là staging riêng. |
| `ConnectionStrings__FocusDb` | Npgsql key/value dùng **Internal Hostname**, không dán thẳng URL dạng `postgresql://`: `Host=<internal-host>;Port=5432;Database=focus_android_staging;Username=<staging-user>;Password=<staging-password>;SSL Mode=Require;Timeout=5`. Nếu mật khẩu có dấu `;` hay quote, dùng cách trích dẫn của Npgsql, đừng nối chuỗi thô. `Require` yêu cầu mã hóa; TLS nội bộ Render dùng chứng chỉ tự ký, không chọn VerifyFull cho hostname nội bộ. |
| `Jwt__Key`, `Jwt__Issuer`, `Jwt__Audience` | Key ngẫu nhiên staging ít nhất 32 byte, riêng môi trường, giữ ổn định qua deploy. Issuer `focus-android-staging`, Audience `focus-android-preview`. |
| `Jwt__AccessMinutes`, `Jwt__RefreshDays`, `SessionTimeout__Enabled` | Ví dụ `15`, `1`, `true`. |
| `Cors__AllowedOrigins__0` | Để trống với APK Android. Chỉ cấu hình khi có web frontend thật, bằng đúng origin HTTPS đã duyệt, không wildcard. |

Không dùng `dotnet ef` làm Start Command. Render chỉ có Pre-deploy Command cho **web service trả phí** (và một số loại service trả phí khác); hơn nữa image cuối đang dùng `aspnet:10.0`, không ship .NET SDK/EF CLI/`psql` hoặc script migration. Để tự động hóa lần sau, cần một runner/ảnh riêng đã được review; không sửa Dockerfile hiện tại trong đợt này. Web service Free có thể ngủ sau 15 phút không có traffic và khởi động nguội khoảng một phút, nên không dùng để đánh giá độ trễ thật. [Pre-deploy](https://render.com/docs/deploys#pre-deploy-command) · [Free](https://render.com/docs/free#spinning-down-on-idle)

### B3. Nghiệm thu từ xa trước khi gửi APK

1. Xác minh URL **HTTPS thật** Render cấp: `GET /health` phải trả HTTP 200 và body `{"status":"healthy"}`. Không dùng URL public giả hoặc host nội bộ của DB trong APK. Health không đủ để xác nhận schema và tài khoản.
2. Dùng các lệnh smoke ở mục 3 với `$base = 'https://<tên-thật>.onrender.com'`, `$run` mới và tài khoản giả mới: register → login → `/auth/me` → tạo việc giả. Xác nhận DB ở Dashboard đã đóng lại truy cập ngoài. Đối chiếu log nếu lỗi, không in token hoặc secret.
3. Build APK với `EXPO_PUBLIC_API_URL=https://<tên-thật>.onrender.com`, không bật cleartext. Cài và chạy luồng phiên/Vườn trên điện thoại thật không cần USB reverse. Chỉ khi cả smoke và kết nối thiết bị đều đạt mới báo APK sẵn sàng cho người thử.

## Kiểm chứng cục bộ ngày 16/12/2026

API Release từ nội dung `Sources` của `0b858c5` chạy độc lập trên loopback với PostgreSQL **18.4** mới, không dùng DB hiện có. SQL idempotent áp thành công cả hai lần; bảng lịch sử có đủ 11 migration, dòng cuối là `20261213153930_SessionNotes`.

Đã kiểm tra `/health`, yêu cầu chưa đăng nhập bị từ chối, đăng ký/đăng nhập tài khoản giả, tạo công việc, bắt đầu một phiên, nhận 409 khi thử bắt đầu lần hai, gửi heartbeat, kết thúc và xem lại phiên, Lịch sử, Thống kê tuần và Vườn. Đã dừng cả API lẫn PostgreSQL thử sau khi kiểm tra. Đây không phải staging từ xa: vẫn phải chạy mục B trên PostgreSQL 17 của môi trường dựng thật rồi thử từ APK trên điện thoại.
