# Hết hạn đơn chờ xác nhận

Mặc định, đơn Pending chưa phân công và chưa có bản ghi thanh toán hết hạn sau 24 giờ kể từ CreatedAt (UTC). Cấu hình `BookingExpiry:PendingMinutes` (1–10080 phút), ví dụ PowerShell:

```powershell
$env:BookingExpiry__PendingMinutes = "1440"
dotnet run --project CarRentalAPI
```

Hạn được tính từ CreatedAt; đổi cấu hình và khởi động lại sẽ áp dụng cả cho đơn Pending hiện có. Không cần migration. Khi triển khai, các đơn Pending cũ đủ điều kiện sẽ tự động hủy. Đơn có thanh toán hoặc đã phân công không bị tự hủy.

Worker chạy ngay khi khởi động và mỗi phút, xử lý tối đa 100 đơn/lượt. Điều kiện cập nhật được kiểm tra lại trong transaction Serializable; việc hủy đơn, giải phóng ticket chưa đóng, tạo thông báo cùng commit. Nếu xung đột hoặc lỗi, worker thử lại ở lượt sau. Đơn hết hạn có thể vẫn giữ lịch cho đến khi worker xử lý; API xác nhận chặn đơn hết hạn dù worker chưa chạy. Không đổi trạng thái xe trực tiếp.

## Kiểm thử thủ công (chỉ trên database thử nghiệm)

1. Đặt `BookingExpiry__PendingMinutes=1`, khởi động API, tạo đơn mới; API trả `pendingExpiresAt`, trang đặt thành công và chi tiết hiển thị giờ GMT+7.
2. Chờ đến hạn và một lượt worker: trạng thái Cancelled, đúng một thông báo hết hạn; đặt lại cùng xe/lịch nếu xe còn trống.
3. Xác nhận một đơn trước hạn: chờ qua hạn, vẫn Confirmed.
4. Sau hạn nhưng trước lượt worker, gọi API xác nhận: HTTP 409. Thử xác nhận đồng thời với worker: không được vừa xác nhận vừa hủy.
5. Khởi động lại API sau khi đơn quá hạn: worker xử lý; khởi động lại lần nữa không tạo thông báo trùng.
6. Kiểm tra đơn Active/Completed/Cancelled và dữ liệu Pending có thanh toán hoặc phân công không bị tự hủy. Kiểm tra ticket chưa đóng liên kết đơn hết hạn được đưa về hỗ trợ chung.
7. Đặt lại cấu hình 1440 sau khi kiểm thử.
