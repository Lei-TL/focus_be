#Requires -Version 5.1
<#
.SYNOPSIS
  Tạo tài khoản test cho môi trường dev qua POST /auth/register.
.DESCRIPTION
  Idempotent: email đã tồn tại (409) được coi là "đã tồn tại", không phải lỗi.
  Email/mật khẩu lấy từ tham số hoặc biến môi trường FOCUS_TEST_EMAIL/FOCUS_TEST_PASSWORD.
  Base URL lấy từ -BaseUrl hoặc FOCUS_API_URL (mặc định http://localhost:5246,
  cổng của `dotnet run` theo launchSettings; luồng compose đặt FOCUS_API_URL).
  Script không in mật khẩu và không ghi ra file.
.EXAMPLE
  ./scripts/dev-register.ps1 -Email dev@example.com -Password 'Secret12345!'
.EXAMPLE
  $env:FOCUS_TEST_EMAIL='dev@example.com'; $env:FOCUS_TEST_PASSWORD='Secret12345!'; ./scripts/dev-register.ps1
#>
[CmdletBinding()]
param(
    [string]$BaseUrl = $(if ($env:FOCUS_API_URL) { $env:FOCUS_API_URL } else { "http://localhost:5246" }),
    [string]$Email = $env:FOCUS_TEST_EMAIL,
    [string]$Password = $env:FOCUS_TEST_PASSWORD,
    [string]$DisplayName = "Dev Test",
    [int]$DefaultSessionMinutes = 50,
    [string]$TimeZoneId = "Asia/Ho_Chi_Minh"
)

# Windows PowerShell 5.1 không nạp sẵn System.Net.Http.
Add-Type -AssemblyName System.Net.Http
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

if ([string]::IsNullOrWhiteSpace($Email)) {
    Write-Host "LỖI: thiếu email. Truyền -Email hoặc đặt FOCUS_TEST_EMAIL." -ForegroundColor Red
    exit 2
}
if ([string]::IsNullOrWhiteSpace($Password)) {
    Write-Host "LỖI: thiếu mật khẩu. Truyền -Password hoặc đặt FOCUS_TEST_PASSWORD." -ForegroundColor Red
    exit 2
}

$uri = "$($BaseUrl.TrimEnd('/'))/auth/register"
$payload = @{
    email                 = $Email
    password              = $Password
    displayName           = $DisplayName
    defaultSessionMinutes = $DefaultSessionMinutes
    timeZoneId            = $TimeZoneId
} | ConvertTo-Json

$handler = [System.Net.Http.HttpClientHandler]::new()
$client = [System.Net.Http.HttpClient]::new($handler)
$client.Timeout = [TimeSpan]::FromSeconds(30)

try {
    $content = [System.Net.Http.StringContent]::new($payload, [System.Text.Encoding]::UTF8, "application/json")
    $response = $client.PostAsync($uri, $content).GetAwaiter().GetResult()
    $status = [int]$response.StatusCode
    switch ($status) {
        201 {
            Write-Host "Đã tạo tài khoản test: $Email (HTTP 201)." -ForegroundColor Green
            exit 0
        }
        409 {
            Write-Host "Tài khoản đã tồn tại: $Email (HTTP 409). Không tạo lại." -ForegroundColor Yellow
            exit 0
        }
        429 {
            Write-Host "LỖI: bị giới hạn tần suất (HTTP 429). Chờ khoảng một phút rồi chạy lại." -ForegroundColor Red
            exit 2
        }
        default {
            $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            Write-Host "LỖI: đăng ký thất bại (HTTP $status). Phản hồi: $body" -ForegroundColor Red
            exit 1
        }
    }
}
finally {
    $client.Dispose()
    $handler.Dispose()
}
