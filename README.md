# Car-Renting-app

## Đăng nhập và khôi phục tài khoản cũ

RENTO chỉ hỗ trợ đăng nhập và đăng ký bằng email/mật khẩu. Google OAuth không còn được sử dụng ở giao diện, API, cấu hình hay dependency. Địa chỉ Gmail vẫn có thể dùng như một email thông thường.

### Khách hàng từng đăng nhập bằng Google

1. Vào `/login` và chọn **Quên mật khẩu?** (hoặc liên kết tạo mật khẩu bằng email đã đăng ký).
2. Nhập email đã dùng với RENTO; không đăng ký tài khoản mới.
3. Mở email khôi phục, đặt mật khẩu mới (8–128 ký tự). Liên kết dùng một lần, hết hạn sau 20 phút.
4. Đăng nhập lại bằng email và mật khẩu mới. ID tài khoản, hồ sơ, đơn thuê và hợp đồng được giữ nguyên. Tài khoản bị khóa không được khôi phục bằng luồng này.

Để gửi email, cấu hình `Email` (SMTP) và `Frontend:BaseUrl` trong API bằng giá trị môi trường triển khai thực tế. Không commit mật khẩu SMTP; dùng user secrets hoặc biến môi trường. Khi không còn truy cập được hộp thư, liên hệ hỗ trợ để xác minh danh tính; không tự tạo tài khoản thay thế hoặc bỏ qua xác minh.

### Ghi chú triển khai

- Giữ nguyên lịch sử EF Core migration, cột và index `Users.GoogleSubject` để không làm mất dữ liệu định danh cũ. Trường này chỉ tương thích schema, không cấp quyền đăng nhập và không được serialize ra JSON. Không cần migration mới cho PR này.
- Nếu môi trường cũ còn thiết lập Google OAuth (user secrets, biến môi trường hoặc OAuth client dành riêng cho RENTO), gỡ các thiết lập OAuth không còn sử dụng. Không xóa cấu hình SMTP/Gmail phục vụ khôi phục mật khẩu.

### Checklist kiểm thử trước khi merge/deploy

- [ ] Build `CarRentalAPI` và `CarRentalFE` bằng .NET 9.
- [ ] `/login` và `/register` không còn nút Google; `POST /auth/google` không tồn tại; không có request đến Google Identity Services.
- [ ] Đăng ký email/mật khẩu, đăng nhập đúng/sai mật khẩu và đăng xuất hoạt động; kiểm tra phân quyền Customer/Staff/Admin.
- [ ] Với tài khoản Google cũ (không có mật khẩu sử dụng được), gửi email khôi phục, đổi mật khẩu, đăng nhập và kiểm tra ID/hồ sơ/lịch sử thuê không thay đổi.
- [ ] Link hết hạn hoặc đã dùng không thể đặt lại mật khẩu; phiên cũ mất hiệu lực sau khi đổi mật khẩu; tài khoản bị khóa không được khôi phục.
