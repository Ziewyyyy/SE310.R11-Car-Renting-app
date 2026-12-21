# Phân quyền RENTO
- Admin: theo dõi nghiệp vụ (chỉ xem xe, hãng/loại, đơn thuê, gia hạn, biên bản giao nhận, hợp đồng và lịch lái thử), quản lý đánh giá, thông báo và tài khoản.
- Staff: quản lý nghiệp vụ xe, đơn thuê, gia hạn, giao nhận, lịch lái thử, hỗ trợ khách (hàng đợi chung và phân công nội bộ); chỉ xem đánh giá, không tự đổi mật khẩu và không dùng thông báo.
- Xác nhận thanh toán tiền mặt do Staff; chuyển khoản do Admin. VNPay chỉ cho Admin xác nhận sau khi callback hợp lệ (Verified). Chỉ Success được tính là đã thanh toán; giữ nguyên giao dịch trước đó. Quy trình hoàn tiền hiện có được giữ nguyên.
- Admin đặt lại mật khẩu Staff tại /admin/staff; không đọc mật khẩu cũ. Hash mật khẩu, thu hồi refresh token và tăng SessionVersion để vô hiệu hóa phiên cũ. Có audit log.
- Không cần migration mới, không thay đổi cấu hình hoặc secrets.

## Kiểm thử dự kiến
Đăng nhập lại bằng Admin, Staff, Customer. Kiểm tra nút/menu và gọi trực tiếp API bằng JWT đúng vai trò. Admin phải nhận 403 khi sửa xe, duyệt đơn/gia hạn, trả/nhận xe, xử lý support, xác nhận Cash. Staff phải nhận 403 khi sửa đánh giá, truy cập notifications, đổi mật khẩu, xác nhận BankTransfer/VNPay. VNPay Pending không được xác nhận; Verified chỉ Admin. Kiểm tra khách xem ticket/ảnh của mình, staff phản hồi ticket. Kiểm tra reset mật khẩu phiên cũ bị vô hiệu hóa. Kiểm tra các workflow cũ: hoàn tiền, ảnh bàn giao, giờ nhận thực tế.

Đã rà soát tĩnh thay đổi trên fe/support. Chưa có .NET SDK ở môi trường làm việc để chạy build hay kiểm thử tích hợp; cần kiểm thử trước khi merge, đặc biệt VNPay sandbox.
