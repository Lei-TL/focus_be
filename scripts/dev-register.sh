#!/usr/bin/env sh
# Tạo tài khoản test cho môi trường dev qua POST /auth/register.
# Idempotent: email đã tồn tại (409) được coi là "đã tồn tại", không phải lỗi.
# Email/mật khẩu lấy từ FOCUS_TEST_EMAIL/FOCUS_TEST_PASSWORD; base URL từ FOCUS_API_URL
# (mặc định http://localhost:5246, cổng của `dotnet run`; luồng compose đặt FOCUS_API_URL).
# Script không in mật khẩu và không ghi ra file.
set -eu

BASE_URL="${FOCUS_API_URL:-http://localhost:5246}"
EMAIL="${FOCUS_TEST_EMAIL:-}"
PASSWORD="${FOCUS_TEST_PASSWORD:-}"
DISPLAY_NAME="${FOCUS_TEST_DISPLAY_NAME:-Dev Test}"
TIME_ZONE_ID="${FOCUS_TEST_TIMEZONE:-Asia/Ho_Chi_Minh}"

if [ -z "$EMAIL" ]; then
    echo "LỖI: thiếu email. Đặt FOCUS_TEST_EMAIL." >&2
    exit 2
fi
if [ -z "$PASSWORD" ]; then
    echo "LỖI: thiếu mật khẩu. Đặt FOCUS_TEST_PASSWORD." >&2
    exit 2
fi

json_escape() {
    printf '%s' "$1" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g'
}

URL="${BASE_URL%/}/auth/register"
BODY=$(printf '{"email":"%s","password":"%s","displayName":"%s","defaultSessionMinutes":50,"timeZoneId":"%s"}' \
    "$(json_escape "$EMAIL")" "$(json_escape "$PASSWORD")" "$(json_escape "$DISPLAY_NAME")" "$(json_escape "$TIME_ZONE_ID")")

OUT=$(curl -s -w '__HTTP_STATUS__%{http_code}' -H 'Content-Type: application/json' -X POST "$URL" -d "$BODY")
STATUS=${OUT##*__HTTP_STATUS__}
RESPONSE=${OUT%__HTTP_STATUS__*}

case "$STATUS" in
    201)
        echo "Đã tạo tài khoản test: $EMAIL (HTTP 201)."
        exit 0
        ;;
    409)
        echo "Tài khoản đã tồn tại: $EMAIL (HTTP 409). Không tạo lại."
        exit 0
        ;;
    429)
        echo "LỖI: bị giới hạn tần suất (HTTP 429). Chờ khoảng một phút rồi chạy lại." >&2
        exit 2
        ;;
    *)
        echo "LỖI: đăng ký thất bại (HTTP $STATUS). Phản hồi: $RESPONSE" >&2
        exit 1
        ;;
esac
