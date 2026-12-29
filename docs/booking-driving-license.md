# Giấy phép lái xe theo đơn thuê

## Triển khai

1. Sao lưu DB; dùng cùng DB role sở hữu schema khi chạy API và migration.
2. Từ thư mục CarRentalAPI, chạy `dotnet ef database update`.
3. Build và khởi động lại API và FE cùng phiên bản. POST /bookings chuyển từ JSON sang multipart/form-data, gồm CarId, PickupDate, ReturnDate, PickupTime, license.
4. Bảng mới BookingDrivingLicenses liên kết BookingId (PK/FK), dữ liệu bytea, MIME, tên tệp chuẩn và UploadedAt. Không sửa/xóa bất kỳ đơn cũ nào. Nếu xóa đơn thuê thì tệp tương ứng bị xóa theo FK cascade.
5. RLS không có policy cho bảng này; migration cũng thu hồi quyền của PUBLIC và các role Supabase anon/authenticated/service_role nếu tồn tại. API dùng DB role tin cậy (thông thường chính role tạo bảng). Không dùng các role của Data API để kết nối backend.
6. Chỉ Admin/Staff có JWT hợp lệ được GET /bookings/{id}/driving-license. Không đưa thông tin file vào API danh sách ngoài cờ HasDrivingLicense. File được trả về attachment với no-store và nosniff; FE tạo blob URL tạm thời, hủy khi đóng modal/đổi đơn/rời trang. PNG/JPG xem trực tiếp, PDF mở tab mới hoặc tải xuống.
7. Kích thước tối đa 5 MiB; backend kiểm tra phần mở rộng và chữ ký đầu tệp (không phải kiểm tra toàn bộ nội dung, quét mã độc hay xác minh GPLX thật). Không dùng GPLX thật trên môi trường demo. Dữ liệu được bảo vệ bằng phân quyền, không có mã hóa cấp ứng dụng; bảo vệ tài khoản DB và bản sao lưu, dùng TLS khi triển khai thực.
8. Rollback migration sẽ xóa bảng và các tệp đã tải, không xóa đơn thuê; cần sao lưu trước rollback.

## Kiểm thử chấp nhận (local DB thử nghiệm)

- Customer tạo đơn mới với PNG, JPG/JPEG và PDF hợp lệ (dùng các khoảng thuê không trùng). Đơn xuất hiện, kiểm tra mỗi dòng file tồn tại với đúng BookingId và kích thước. Tạo đơn không có tệp, tệp rỗng, tệp > 5 MiB, tệp .exe hoặc tệp văn bản đổi đuôi .png: bị từ chối, không thêm đơn.
- Tạo đơn cùng xe/thời gian bị trùng: API trả 409, không có tệp rời.
- Admin vào /admin/rentals, Staff vào /staff/rentals, mở chi tiết đơn vừa tạo; xem ảnh hoặc mở/tải PDF, đối chiếu nội dung. Đóng modal rồi mở đơn khác: không còn ảnh của đơn trước.
- Đơn cũ trước migration: hiển thị “Chưa có giấy phép”; GET tệp của đơn cũ trả 404.
- Dùng JWT Customer (kể cả chủ đơn) gọi GET tệp: 403; không JWT: 401; JWT Admin/Staff: 200, Content-Disposition attachment, Cache-Control no-store. Thử JWT hết hạn: 401.
- Nếu dùng Supabase, gọi Data API bằng anon/authenticated: không đọc được bảng file. Kiểm tra trực tiếp qua role PostgreSQL backend.
- Thử xóa một đơn demo không còn FK phụ thuộc: tệp liên quan cũng bị xóa, các đơn khác vẫn nguyên vẹn.
- Build FE và BE: `dotnet build` trong mỗi thư mục; kiểm tra EF snapshot bằng `dotnet ef migrations has-pending-model-changes` (API).
