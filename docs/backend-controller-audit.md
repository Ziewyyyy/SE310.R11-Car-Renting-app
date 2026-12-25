# Rà soát backend RENTO

## Phạm vi

Rà soát 75 file C# và project (controller, service, models, DTO, repository, DbContext, Program) trên main sau PR #55. Không sửa migration, dữ liệu, cấu hình VNPay hay frontend. Giữ nguyên HTTP method, URL, dữ liệu trả về của các API đang được frontend sử dụng. Không thay thế quy trình nghiệp vụ nhiều bảng bằng các lệnh cập nhật trạng thái rời rạc.

## Phân trách nhiệm

| Controller | Nghiệp vụ |
| --- | --- |
| Auth, PasswordRecovery | Đăng ký/đăng nhập, refresh/logout và khôi phục mật khẩu; không nhập chung vì chính sách xác thực khác nhau |
| Users | Hồ sơ cá nhân, avatar, đổi mật khẩu cá nhân và danh sách người dùng |
| ManagedAccounts | Tạo nhân viên, đặt lại mật khẩu nhân viên, khóa/quyền tài khoản và audit |
| AdminCustomers | Hồ sơ và lịch sử thuê của khách hàng cho admin |
| Admin | Dashboard và kiểm tra phiên admin |
| StaffSession | Kiểm tra phiên nhân viên |
| Reports | Tạo, xem, lưu và xuất báo cáo; chỉ Admin |
| Cars, CarBrands, CarCategories | Xe, hãng và loại xe |
| Bookings (+ Handover) | Đặt/xác nhận thuê, yêu cầu trả, kiểm tra nhận/trả và hoàn tất đơn |
| Contracts (+ Documents) | Hợp đồng, chuẩn bị PDF, tải bản ký và bàn giao trong cùng transaction |
| Payments (+ VnPayRefund) | Thanh toán, IPN, hoàn tiền và đối soát |
| RentalExtensions | Yêu cầu/duyệt gia hạn, cập nhật lịch và hợp đồng |
| TestDrives | Lịch lái thử |
| Reviews, SupportRequests, Notifications | Đánh giá, hỗ trợ, thông báo theo phân quyền riêng |

## Logic dùng chung

- `BookingSchedule`: trạng thái giữ lịch, lịch đã xác nhận, lượt thuê đang hoạt động và khoảng thời gian xung đột. Giữ phương thức xác nhận đơn không chặn các Pending khác, trong khi tạo đơn/gia hạn/lái thử kiểm tra cả Pending như trước.
- `PaymentAccounting`: tổng tiền thành công, hoàn đã ghi nhận và yêu cầu hoàn chưa giải quyết.
- `RefundResolution`: trạng thái PendingGateway chỉ giải quyết một lần; lưu audit và thông báo cùng transaction. Không tự gửi lại yêu cầu hoàn tiền chưa đối soát.
- `CarStatusService`: cùng thông báo bảo dưỡng khi sửa xe hoặc hoàn tất trả xe.
- `ContractTemplateRenderer`: điền mẫu DOCX; `ContractPdfConverter` vẫn xử lý PDF.
- `DatabaseConflicts`: nhận biết lỗi serialization PostgreSQL, không còn phụ thuộc service lịch thuê cho lỗi này.
- `ImageContent`, `Common`: nhận diện PNG/JPEG, lấy ID từ claims và kiểm tra quyền xem dữ liệu khách.
- Tạo nhân viên dùng cùng một hàm trong ManagedAccounts, giữ URL và cấu trúc phản hồi riêng của API cũ; API admin/accounts/staff vẫn yêu cầu mật khẩu admin. API users/staff vẫn cho admin hợp lệ tạo nhân viên bằng JWT và bổ sung rate limit auth. Không lưu mật khẩu thô.
- Danh sách hợp đồng dùng chung phép chiếu dữ liệu; chính sách xem của khách vẫn giới hạn đơn của mình.

## Điều chỉnh hành vi có chủ đích

- PUT/PATCH xe không thể chuyển Inactive khi còn đơn đang giữ lịch như quy tắc xóa mềm.
- Trạng thái hợp đồng phải khớp trạng thái đơn; không thể dùng PATCH hợp đồng để bỏ qua giao/trả xe.
- Điểm/số lượng đánh giá công khai chỉ lấy Approved.
- Lọc hỗ trợ với status rỗng trả danh sách như khi không truyền bộ lọc.
- Xác nhận thanh toán giữa hai thao tác đồng thời có lỗi serialization sẽ trả HTTP 409.
- Khi trả xe và chọn Maintenance, phát thông báo bảo dưỡng tới admin bằng quy tắc chung.

## Kiểm chứng trước merge

Đã đối chiếu tĩnh 115 cặp HTTP method/route trước-sau và các nhóm role được khai báo; không phát hiện route biến mất hoặc trùng. Kiểm tra tĩnh không thay thế build và integration test.

Cần chạy trên máy có .NET 9, PostgreSQL và cấu hình test (không sử dụng VNPay production):

- [ ] dotnet build CarRentalAPI/CarRentalAPI.csproj; dotnet build CarRentalFE/CarRentalFE.csproj
- [ ] Admin xem/lưu/xuất báo cáo; Staff bị từ chối truy cập báo cáo; /staff/session chỉ Staff.
- [ ] Tạo nhân viên bằng cả hai URL; thử email trùng, admin password sai, role Staff/Customer bị từ chối; đặt lại mật khẩu và kiểm tra phiên cũ bị thu hồi.
- [ ] CRUD hãng/loại xe; tìm xe có booking/lái thử trùng giờ, xe thuê/đã ngừng hoạt động; kiểm tra ngày kết thúc khớp ngày bắt đầu.
- [ ] Xác nhận/từ chối Pending, thuê → thanh toán → kiểm tra nhận → PDF đã ký → giao xe → yêu cầu trả → kiểm tra trả; không bỏ qua bước.
- [ ] Kiểm tra hai yêu cầu xác nhận thanh toán đồng thời và phân quyền Staff tiền mặt/Admin VNPay.
- [ ] Hoàn tiền sandbox: chỉ giải quyết PendingGateway một lần, lưu audit/thông báo và không gửi lại yêu cầu chưa đối soát.
- [ ] Xe có Pending/Confirmed không được Inactive qua PUT/PATCH/DELETE; chuyển Maintenance khi trả xe có thông báo.
- [ ] Thử sửa trạng thái hợp đồng trái booking phải trả 409; hợp đồng đã hoàn thành không thể mở lại bằng PATCH.
- [ ] Điểm xe chỉ tính Approved; ẩn/duyệt đánh giá đồng bộ danh sách và điểm.
- [ ] Avatar/hình kiểm tra nhận-trả/ảnh hỗ trợ PNG/JPEG; ảnh sai loại bị từ chối; quyền xem và ghi chú nội bộ được giữ nguyên.
- [ ] Khách xem hợp đồng chỉ của mình; admin/staff xem danh sách đủ; kiểm tra PDF xuất và các bản đã ký.

Các công thức doanh thu (tiền thu gộp, tiền cọc/hoàn tiền), chính sách giá, quyền truy cập tài khoản và thời hạn VNPay giữ nguyên ngoài các điểm được ghi rõ. Cần thống nhất nghiệp vụ trước khi thay đổi những chỉ số này.
