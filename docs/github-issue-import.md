# Nhập GitHub issue vào Focus

Tính năng chỉ đọc issue công khai. Không đăng nhập GitHub, không đọc nội dung bình luận và không thay đổi trạng thái issue. Các endpoint dưới đây yêu cầu đăng nhập Focus.

| Endpoint | Kết quả |
| --- | --- |
| `GET /work-items/github/preview?url=...` | Trả về tiêu đề, repository, số issue, URL chuẩn và ID nguồn; không ghi task hoặc phiên. |
| `POST /work-items/github/import`, JSON `{"url":"..."}` | Trả về task đã liên kết hoặc tạo một task mới (Coding, M). Không bắt đầu phiên, không sửa tiêu đề hay trạng thái người dùng đã chỉnh. |
| `GET /work-items/{id}/focus-summary` | Đếm các phiên đã kết thúc, kể cả phiên huỷ; cộng số giây đã ghi nhận của phiên hoàn tất. Không cộng thời gian dự kiến, thời gian nghỉ hoặc phiên đang chạy. |

Tính duy nhất dựa trên tài khoản Focus và ID số do GitHub cung cấp, không dựa vào tiêu đề hay đoạn link được dán. Cần áp dụng migration `20261218015439_GitHubLinkedWorkItems` trước khi chạy phiên bản API này. Task cũ giữ nguyên, trường `githubIssue` của chúng là null.

API chỉ gọi `https://api.github.com` và không theo redirect. Kết quả thành công được giữ tối đa hai phút để thao tác xem trước rồi nhập không cần gọi GitHub hai lần. Link pull request bị từ chối kể cả khi được viết dưới dạng `/issues/<số>`. Kết quả 404 không phân biệt issue riêng tư với issue không tồn tại. Giới hạn lượt đọc hoặc sự cố kết nối không tạo task mới. Nếu một repo đã đổi tên và đường dẫn cũ trả redirect, hãy dán link hiện tại.

Kiểm tra riêng luồng này với PostgreSQL tạm của bộ kiểm thử (cần Docker):
```shell
dotnet test Tests/Focus.Tests/Focus.Tests.csproj --filter "FullyQualifiedName~GitHubIssue"
```
