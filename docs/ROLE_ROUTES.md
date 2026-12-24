# Tách frontend Admin và Staff

## Cấu trúc
- `Components/Pages/admin/`: các route `/admin/...`, chỉ Admin.
- `Components/Pages/staff/`: các route `/staff/...`, chỉ Staff.
- `Components/Operations/`: component dùng chung, không khai báo route. Các thao tác được phân quyền qua role đã được API xác minh, tránh nhân đôi code nghiệp vụ.
- `AdminLayout.razor`, `StaffLayout.razor`, `CustomerLayout.razor`: layout theo vai trò.
- `AreaAccessGate.razor`: hỏi API `admin/session`, `staff/session` hoặc `users/customer-session` trước khi render trang, kiểm tra lại khi đổi URL. Sai role: không render trang, hiển thị đường dẫn quay về khu vực đúng. Backend tiếp tục áp dụng JWT và Authorize ở từng action.
- Đăng nhập: Admin → /admin/dashboard, Staff → /staff/dashboard, Customer → /user/profile.
- Các API nghiệp vụ như admin/dashboard, admin/reports được giữ nguyên vì cả Admin và Staff có quyền đọc; không nhầm API path với route giao diện.
- /admin/support không còn tồn tại; hỗ trợ chuyển sang /staff/support. /staff/notifications, /staff/customers và /staff/staff không được khai báo. Trang công khai /cars và login/register giữ nguyên.

## Ma trận phân quyền
| Nghiệp vụ | Admin | Staff |
| --- | --- | --- |
| Dashboard, xem/lưu báo cáo | Có | Có |
| Xuất báo cáo | Có | Không |
| Xe, hãng, loại | Xem | Thêm, sửa, ngừng hoạt động / CRUD theo API |
| Đơn thuê | Xem | Xác nhận, từ chối |
| Gia hạn, lái thử | Xem | Xử lý |
| Hợp đồng/biên bản | Xem | Giao xe, tạo hợp đồng, nhận xe, trả xe |
| Thanh toán | Xem tất cả; xác nhận chuyển khoản/VNPay | Xem tất cả; xác nhận tiền mặt |
| Ghi nhận hoàn tiền | Không tiền mặt; VNPay gateway và đối soát | Tiền mặt |
| Quản lý khách hàng | Có | Không |
| Hỗ trợ | Không truy cập chi tiết ticket | Tiếp nhận, phân công, phản hồi, đóng |
| Đánh giá | Xem, duyệt, ẩn, trả lời, xóa | Chỉ xem |
| Thông báo | Xem, gửi, đánh dấu, xóa | Không |
| Tài khoản cá nhân | Sửa hồ sơ, đổi mật khẩu | Chỉ sửa hồ sơ |
| Quản lý nhân viên | Tạo, đặt lại mật khẩu (không đọc mật khẩu cũ) | Không |

Nhân viên không tự đặt lại mật khẩu qua email: cả tạo token và sử dụng token cũ đều kiểm tra role, Admin vẫn có thể đặt lại mật khẩu cho Staff. Khôi phục khách hàng và Admin đủ điều kiện được giữ. Không có thay đổi schema hoặc dữ liệu cũ.

## Kiểm thử
Chạy tại root repository:

```powershell
python scripts/check_role_routes.py
dotnet build CarRentalAPI/CarRentalAPI.csproj
dotnet build CarRentalFE/CarRentalFE.csproj
```

Sau khi chạy API local (xem launchSettings.json), chạy smoke test GET bằng ba tài khoản test, không chia sẻ mật khẩu/token:

```powershell
python scripts/smoke_role_api.py --api http://localhost:5110
```

Kiểm thử giao diện thủ công với DB thử nghiệm:
1. Đăng nhập lần lượt Admin, Staff, Customer. Kiểm tra URL đích và toàn bộ link sidebar, cả link từ Dashboard và Hỗ trợ.
2. Staff nhập trực tiếp /admin/dashboard, /admin/staff, /admin/notifications, /user/account-info: chỉ thông báo từ chối, không render trang. Admin nhập /staff/dashboard, /staff/support: tương tự. Customer thử hai khu vực vận hành. Đăng xuất, nhập URL bảo vệ: không render.
3. Staff: tạo/sửa xe, duyệt đơn, xác nhận Cash, giao xe khi đủ thanh toán, kiểm tra nhận/trả theo trạng thái, gia hạn, hỗ trợ. Admin: chỉ xem các màn hình vận hành, không có nút thao tác. Thử thao tác API trái quyền bằng dữ liệu test phải nhận 403.
4. Cả hai mở cùng giao dịch: Staff chỉ xác nhận/ghi hoàn Cash; Admin chỉ xác nhận/ghi hoàn chuyển khoản/VNPay; VNPay gateway/đối soát chỉ Admin. Thử xác nhận/hoàn sai role bằng giao dịch test, API phải 403.
5. Staff chỉ xem review; Admin duyệt/ẩn/trả lời/xóa. Staff không có tab thông báo và GET notifications phải 403. Staff không đổi mật khẩu qua users/me/password, không phát token quên mật khẩu; Admin đặt lại từ /admin/staff.
6. Kiểm tra người dùng thường vẫn đặt xe, thanh toán, hỗ trợ, đánh giá, thông báo. Kiểm tra /cars công khai và login/register không bị chặn.
7. Với tài khoản test đã bị vô hiệu/đổi role/hết hạn JWT, tải lại hay chuyển URL bảo vệ phải bị từ chối; API mutation không được thành công.

Kiểm tra tĩnh không thay thế build hoặc test với PostgreSQL. Không dùng các thao tác thay đổi dữ liệu trên DB sản xuất.
