# Report — sửa lỗi 500 khi client gửi `clientTs` lệch UTC

- Task/role/ngày: CODE, defect fix đã được anh duyệt, 2026-11-02.
- Phạm vi: nhánh `m3/sessions`, HEAD ban đầu 8322d46, cây sạch (chỉ `.codex_tmp/`).
- Người nhận tiếp theo: REVIEWER / anh.

## 1. Root cause (đã tự kiểm chứng, khớp kết luận của supervisor)

`POST /sessions/{id}/events` dựng `INSERT INTO activity_events` bằng raw SQL nhiều dòng.
Tham số `p{i}_cts` nhận nguyên `DateTimeOffset` do client gửi lên:

- `Sources/Infrastructure/SessionModule/Persistence/SessionStore.cs:116` — `new NpgsqlParameter($"p{i}_cts", e.ClientTs)`.
- Các tham số thời gian khác (`p{i}_sts`, `p{i}_ca`, `p{i}_ua`) lấy từ đồng hồ server nên offset = 0, không lỗi.

Npgsql chỉ nhận offset 0 cho `timestamp with time zone`. Client ở Asia/Ho_Chi_Minh (+07:00) làm
Npgsql ném `ArgumentException`, endpoint không catch → HTTP 500, mất toàn bộ event của lô.

Luồng đầy đủ đã đọc trước khi sửa: `RecordSessionEventsRequest.ClientTs` (System.Text.Json giữ
nguyên offset) → `RecordSessionEventsEndpoint.cs:30` gọi `SessionEventData.FromRaw` →
`SessionApplicationService.RecordEventsAsync` (tính `IsSuspicious`) → `SessionStore`.

## 2. Điểm chuẩn hoá đã chọn và lý do

Chọn `SessionEventData.FromRaw` (`Sources/Application/SessionModule/Contracts/RecordSessionEvents.cs:13`,
thêm `.ToUniversalTime()`):

- Đây là boundary cuối cùng mà dữ liệu còn là ý định của client; mọi đường ghi sản xuất đi qua nó.
  `FromRaw` chỉ được gọi ở một chỗ duy nhất (endpoint mapping, `RecordSessionEventsEndpoint.cs:30`)
  nên hoặc sửa ở `FromRaw` hoặc ở dòng endpoint đều che hết; `FromRaw` gọn hơn và không đụng nghiệp vụ.
- Một điểm duy nhất, không rải `.ToUniversalTime()` ở Infrastructure/Application nhiều tầng.
- Khớp thông lệ sẵn có của repo: work item đã chuẩn hoá `deadline?.ToUniversalTime()` khi nhận command
  (`WorkItemApplicationService.cs:17` và `:47`). Session là nơi duy nhất bỏ sót lớp lỗi này.
- Không đổi validate, không đổi shape request/response, không đổi OpenAPI, không migration, không đổi
  loại cột. Instant lưu vẫn đúng là thời điểm wall-clock client gửi, chỉ khác cách biểu diễn.

## 3. Tệp thay đổi

| Tệp | Thay đổi |
| --- | --- |
| `Sources/Application/SessionModule/Contracts/RecordSessionEvents.cs` | `.ToUniversalTime()` trong `FromRaw` + comment lý do (3 dòng diff) |
| `Tests/Focus.Tests/SessionEventsIntegrationTests.cs` | test mới `Client_ts_with_non_utc_offset_is_accepted_and_stored_in_utc` |
| `Tests/Focus.Tests/SessionEventsApplicationTests.cs` | test mới `FromRaw_normalises_client_ts_offset_to_utc` (theory +7/−5/0) |
| `TASKS/FE_BE_CONTRACTS.md:41` | ghi hành vi server lưu `clientTs` đã chuẩn hoá UTC, nhận mọi offset ISO 8601 — **đã sửa trên đĩa nhưng chưa commit**, vì `TASKS/` nằm trong `.git/info/exclude` dòng 17 và TEAM_ROLES mục 6 cấm commit `TASKS/`. Anh/ARCHITECT quyết định có force-add hay không. |

Test integration gửi body thật có `+07:00` (assert `"+07:00"` có mặt trong JSON trước khi gửi),
mốc lấy từ đồng hồ (`DateTimeOffset.UtcNow.ToOffset(+07:00)`, đã làm tròn xuống microsecond vì
PostgreSQL `timestamptz` chỉ giữ tới microsecond) — không dùng ngày cố định nên không hỏng theo thời gian.
Test unit dùng ngày cố định vì chỉ kiểm tra phép chuyển đổi thuần túy, không so với `Now`.

## 4. Bằng chứng đỏ → xanh (số liệu thật, không suy diễn)

Viết test trước, chạy trước khi sửa:

| Bước | Lệnh | Kết quả |
| --- | --- | --- |
| RED unit | `dotnet test ... --filter FullyQualifiedName~FromRaw_normalises_client_ts_offset_to_utc` | **Failed 2, Passed 1, Total 3**, exit 1 — `Expected: 00:00:00 / Actual: 07:00:00` và `-05:00:00` (case offset 0 vẫn đạt) |
| RED integration (code test cuối cùng, fix đang stash) | `dotnet test ... --filter FullyQualifiedName~Client_ts_with_non_utc_offset` | **Failed 1, Passed 0, Total 1**, exit 1 — `System.ArgumentException : Cannot write DateTimeOffset with Offset=07:00:00 to PostgreSQL type 'timestamp with time zone', only offset 0 (UTC) is supported. (Parameter 'value')`, stack qua `Npgsql...DateTimeOffsetConverter.WriteCore` → `SessionStore.cs:124` |
| FULL SUITE TRƯỚC FIX (chỉ stash dòng sửa, giữ nguyên test) | `dotnet test Tests/Focus.Tests/Focus.Tests.csproj -c Release --nologo` | **Failed 3, Passed 234, Skipped 0, Total 237**, exit 1 — đúng 3 test mới, không có hỏng hóc nào khác |
| GREEN targeted sau fix | same filter | **Passed 4, Failed 0, Total 4**, exit 0 |
| FULL SUITE SAU FIX | `dotnet test Tests/Focus.Tests/Focus.Tests.csproj -c Release --nologo` | **Failed 0, Passed 237, Skipped 0, Total 237**, exit 0, duration 43 s |
| BUILD | `dotnet build Sources/Web_Apis.slnx -c Release --nologo` | 0 Warning, 0 Error, exit 0 |

### 4b. Re-run và hiện tượng flake của hạ tầng (anh nên biết)

Chạy lại đúng lệnh full suite một lần nữa thì **Failed 54, Passed 183, Total 237**; toàn bộ lỗi là
`System.InvalidOperationException : Isolated PostgreSQL did not become ready` (`PostgresFixture.cs:46`),
rải trên 8 class không liên quan (SessionStart, WorkItemUpdate, SessionTimeout, SessionCurrent,
WorkItemStatus, MigrationUpgrade…), không có lỗi assertion nghiệp vụ nào. Kiểm tra môi trường:
`docker run` một container `postgres:17` lẻ vẫn ready trong <8 s, `docker info` báo
`MemTotal=8243576832` (Docker Desktop chỉ 8 GB). Kết luận: xUnit khởi động song song ~15 fixture nên
hàng chục container postgres cùng lúc, thiếu RAM nên vượt vòng chờ ready 10 s — **flake hạ tầng, không
phải code**. Bằng chứng: chạy lại với runsettings serial (`.codex_tmp/serial.runsettings`,
`MaxParallelThreads=1`, `ParallelizeTestCollections=false`):

| Lệnh | Kết quả |
| --- | --- |
| `dotnet test ... -c Release --no-build --settings .codex_tmp/serial.runsettings` | **Failed 0, Passed 237, Skipped 0, Total 237**, exit 0, duration 2 m 25 s |

Cả ba lần xanh đều là 237/237; các lần đỏ chỉ dừng ở bootstrap container. Đề xuất cho REVIEWER và các
lượt sau: chạy full suite với serial runsettings hoặc chia nhỏ `--filter Category=Integration`, vì một
lệnh song song trên máy 8 GB không ổn định (CONTEXT đã ghi "chưa chạy full-parallel một lệnh",
"FIFO lock có thể flake").

Không sửa, không xoá, không skip bất kỳ test cũ nào: toàn bộ test cũ giữ nguyên số lượng và cùng xanh.
Riêng bộ rule `IsSuspicious` (unit ±300/±301 và integration `Suspicious_flags_beyond_300_seconds`) xanh
mà không cần chỉnh — phép trừ `DateTimeOffset` đã so theo instant nên chuẩn hoá offset không đổi kết quả.

## 5. Audit cùng lớp lỗi trên toàn `Sources/`

Client chỉ đưa `DateTimeOffset` vào đúng 3 field (tìm trong mọi `*Request.cs`):

1. `SessionEventInput.ClientTs` — lỗi này, đã sửa tại boundary.
2. `CreateWorkItemRequest.Deadline` — **đã được chuẩn hoá sẵn** tại `WorkItemApplicationService.cs:17`.
3. `UpdateWorkItemRequest.Deadline` — **đã được chuẩn hoá sẵn** tại `WorkItemApplicationService.cs:47`.

Các đường còn lại đều là đồng hồ server (offset 0), không ảnh hưởng:
`Session.StartedAtServer/EndedAtServer` (`clock.GetUtcNow()`), `BaseEntity.CreatedAt/UpdatedAt`
(interceptor + `now = serverTs` trong raw SQL), `RefreshToken.ExpiresAt/RevokedAt` và JWT expiry
(`JwtTokenIssuer.cs:30` tính từ clock; Login/Register/Refresh request không có field timestamp nào).
`CloseExpiredActiveSessionsAsync(now)` và `FromSql` `FOR UPDATE` chỉ bind Guid/clock.
Timestamp trong response đọc từ DB nên luôn là UTC. `NpgsqlParameter` duy nhất nhận input client là
dòng 116 đã sửa. **Không phát hiện thêm lỗi cùng lớp nào chưa được sửa.**

Finding còn mở (cố ý không sửa, ngoài phạm vi một dòng): ghi trực tiếp bằng constructor positional
`new SessionEventData(...)` sẽ đi vòng qua `FromRaw`. Hiện chỉ unit test dùng đường này, không có
đường nào ghi DB. Nếu sau này thêm entry point mới, nên ép chuẩn hoá trong thân constructor của record.

## 6. Liên quan FE retry amplifier

500 trên chính endpoint này là thứ khiến frontend resend mãi một `clientEventId` (FE tự-owned, đã để
yên theo yêu cầu). Owner FE nên biết: BE đã sửa, endpoint trả 200 và `duplicateCount` cho retry trùng id.

## 7. Chưa kiểm chứng / còn nợ

- **Gate Debug theo tài liệu (`dotnet build Sources/Web_Apis.slnx` không `-c`) không chạy được** ở lượt
  này: tiến trình `WebApis.exe` PID 24588 (API đang chạy `--urls http://127.0.0.1:5246` do phiên khác sở
  hữu, khởi động 09:36) khóa `Sources/WebApis/bin/Debug/net10.0/Application.dll`. Error thật:
  `MSB3027 ... The file is locked by: "WebApis (24588)"`, exit 1. Em không kill/restart tiến trình khác
  (TEAM_ROLES mục 6), nên chạy toàn bộ gate ở `-c Release`. Build Debug xanh đã tình cờ chạy được ở lần
  đầu tiên (trước khi dòng Application.dll thay đổi), nhưng code cuối cùng chỉ được compile ở Release.
- **Chưa retest live trên API dev 5246**: process đó đang giữ assembly bản cũ, restart thì phạm vi hạn
  chế môi trường. Đường lỗi đã được tái hiện và kiểm chứng thật qua `PostgresFixture` (container
  `postgres:17` + `WebApplicationFactory`), nhưng 500 hết xảy ra trong môi trường dev thì chưa đo lại.
- `dotnet format --verify-no-changes` không chạy: repo không có `.editorconfig` và không tài liệu nào
  ghi gate formatter (build Release 0 warning).
- `.codex_tmp/serial.runsettings` chỉ là file tạm để né flake RAM, **không commit** và chưa được đưa vào
  quy trình nghiệm thu chính thức; anh/ARCHITECT quyết định có thành gate chuẩn hay không.
- Dòng `TASKS/FE_BE_CONTRACTS.md` chưa vào git (giải thích ở mục 3).
- Container test: `docker ps -a --filter name=focus-test-` cuối lượt trả về rỗng; không xóa container nào
  không do lượt mình tạo, `focus-local-postgres-1` và các port 8081/8082/8093 không bị đụng tới.
