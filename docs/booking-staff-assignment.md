# Phân công nhân viên theo đơn thuê

- Nhân viên A và B cùng thấy đơn Pending chưa phân công, được xem giấy phép để xác nhận.
- Xác nhận là thao tác nhận đơn: cập nhật Status và AssignedStaffId từ JWT trong cùng transaction Serializable, chỉ khi Pending và chưa có người phụ trách. Có audit log. B không thể tiếp quản đơn của A bằng cách gọi API trực tiếp.
- Sau xác nhận, Staff chỉ thấy các đơn mình phụ trách và các đơn Pending chưa gán. Biên bản, giấy phép, hợp đồng (kể cả tải PDF), gia hạn, thanh toán/hoàn tiền mặt và trả xe được kiểm tra theo đơn. Admin giữ quyền giám sát và xác nhận/hoàn chuyển khoản như trước; Customer vẫn quản lý đơn của chính mình. Dashboard của Staff chỉ hiện danh sách đơn/yêu cầu liên quan; số liệu đội xe/doanh thu tổng hợp vẫn phục vụ vận hành.
- Một khách có thể có nhiều đơn; người phụ trách được lưu theo từng đơn, không khóa vĩnh viễn khách hàng vào một nhân viên. Khi tạo hỗ trợ, khách chọn đơn hoặc hệ thống tự định tuyến nếu chỉ có một đơn đang xử lý. Nhiều đơn đang xử lý bắt buộc chọn. Với hỗ trợ liên quan đơn cũ, chọn đơn tương ứng. Hỗ trợ chung không liên quan đơn vẫn dùng hàng đợi khi không có đơn đang xử lý.
- Ticket liên kết qua BookingId; chỉ nhân viên phụ trách booking mới thấy và thao tác (kể cả ảnh, phản hồi nội bộ, đóng). Không thể đổi nhân viên ở ticket gắn đơn. Ticket gửi trước xác nhận chờ nhân viên tiếp nhận khi xác nhận; khi đơn Pending bị hủy/từ chối, ticket mở được đưa lại hỗ trợ chung. Ticket cũ chưa rõ đơn có thể được khách liên kết từ hội thoại đang mở.
- Đơn cũ chưa lưu người xác nhận: migration **không đoán nhân viên**, không xóa dữ liệu và không tự gán theo người thanh toán. Admin mở Đơn thuê → Chi tiết → chọn nhân viên → Lưu phân công. Chỉ Admin được phân công đơn cũ chưa gán hoặc thay nhân viên đã khóa, có audit log; không đổi nhân viên còn hoạt động. Không cho Staff tự nhận đơn đã xác nhận.
- Đặt lịch lái thử và quản lý đội xe vẫn là nghiệp vụ độc lập.

## Triển khai
Dừng API cũ, sao lưu database, chạy từ thư mục CarRentalAPI:

```powershell
dotnet ef database update
dotnet build
dotnet run
```

Build/chạy frontend trong CarRentalFE. Chỉ migration EF thêm AssignedStaffId và BookingId (nullable, có FK và index); tương thích PostgreSQL local/Supabase. Không cần xóa dữ liệu; khi reset DB bằng SQL, phải xóa SupportRequests liên quan trước Bookings vì FK Restrict.

## Kiểm thử trên DB thử nghiệm
1. Tạo 2 tài khoản Staff và 1 Customer. Customer tạo đơn Pending mới, có GPLX và lịch không trùng.
2. Chuẩn bị access token Customer, Staff A, Staff B và Admin bằng biến môi trường RENTO_CUSTOMER_TOKEN, RENTO_STAFF_A_TOKEN, RENTO_STAFF_B_TOKEN, RENTO_ADMIN_TOKEN.
3. Chạy:
```powershell
python scripts/test_booking_assignment.py --apply-to-test-db --booking-id <ID> --base-url http://localhost:5110
```
Script thực sự xác nhận đơn, tạo ticket, thanh toán tiền mặt trên DB thử nghiệm; chỉ sử dụng với DB test.
4. Hoàn thành kiểm tra nhận xe, xuất và tải PDF đã ký, giao xe bằng nhân viên thắng ở bước trên. Staff còn lại không thấy và gọi API trực tiếp phải bị chặn.
5. Customer gia hạn, yêu cầu trả xe; chỉ nhân viên được gán duyệt gia hạn và hoàn tất trả xe. Thử thanh toán chuyển khoản riêng, Admin vẫn xác nhận được. Kiểm tra hoàn tiền mặt và chuyển khoản theo role cũ.
6. Thử Admin gán đơn cũ, và thử đổi nhân viên đang hoạt động (phải bị từ chối); khóa tài khoản nhân viên rồi phân công lại, kiểm tra ticket cũng đi theo người mới.
7. Tạo hai đơn của cùng khách và chọn hai nhân viên khác nhau; mỗi người chỉ đọc/trả lời ticket gắn đơn mình. Thử Customer truyền BookingId của người khác (phải bị từ chối). Bấm hỗ trợ từ modal lịch sử đơn và kiểm tra đơn được chọn sẵn.

Lưu ý: môi trường soạn PR không có .NET SDK/PostgreSQL chạy dự án, chưa chạy build hoặc smoke test HTTP. Đã kiểm tra diff và cú pháp Python; cần chạy các bước trên trước merge.
