# Quy trình nhận xe, trả xe, VNPay

## Cài đặt và cập nhật DB
Thay đổi gồm migration nullable `ReturnAppointmentAt` và `VnPayExpiresAt`; không xóa dữ liệu cũ.
Sao lưu PostgreSQL trước khi nâng cấp; chạy từ root repository:

```powershell
dotnet build CarRentalAPI/CarRentalAPI.csproj
dotnet build CarRentalFE/CarRentalFE.csproj
dotnet ef database update --project CarRentalAPI/CarRentalAPI.csproj
python scripts/check_handover_vnpay.py
```

Không chạy migration trên cơ sở dữ liệu sản xuất trước khi kiểm thử. Các đơn đã bàn giao trước nâng cấp vẫn có thể bổ sung biên bản nhận xe, đơn yêu cầu trả trước nâng cấp vẫn được xử lý. Giao dịch VNPay cũ không có trường hết hạn mới giữ khoảng 15 phút ban đầu; giao dịch mới có 2 phút.

## Cấu hình VNPay Sandbox
Đăng ký merchant sandbox trên [VNPay Sandbox](https://sandbox.vnpayment.vn/). Dùng TmnCode và HashSecret của merchant của bạn, không commit hoặc gửi bí mật lên GitHub. Thiết lập biến môi trường PowerShell trong cửa sổ chạy backend (thay các placeholder):

```powershell
$env:VNPay__TmnCode = "<TMN_CODE_SANDBOX>"
$env:VNPay__HashSecret = "<HASH_SECRET_SANDBOX>"
$env:VNPay__BaseUrl = "https://sandbox.vnpayment.vn/paymentv2/vpcpay.html"
$env:VNPay__RefundUrl = "https://sandbox.vnpayment.vn/merchant_webapi/api/transaction"
$env:VNPay__ReturnUrl = "https://<public-api-domain>/payments/vnpay/return"
$env:VNPay__FrontendReturnUrl = "http://localhost:5088/user/payments"
$env:VNPay__RefundServerIp = "<IP_MAY_CHU_GOI_VNPAY>"
dotnet run --project CarRentalAPI/CarRentalAPI.csproj
```

- Cấu hình IPN trong merchant VNPay: `https://<public-api-domain>/payments/vnpay/ipn`. IPN phải truy cập được qua HTTPS từ VNPay; localhost không phải endpoint công khai. Dùng domain HTTPS của API thử nghiệm hoặc HTTPS tunnel thuộc quyền kiểm soát của nhóm; không mở PostgreSQL ra internet.
- Return URL chỉ đưa khách về lịch sử giao dịch; không ghi nhận thanh toán từ browser return. IPN xác minh HMAC SHA512, merchant, mã giao dịch, số tiền và trạng thái. Kết quả hợp lệ chuyển `Verified`; Admin xác nhận `Success`. Staff xác nhận tiền mặt. Nếu IPN chưa đến, đợi và tải lại; không tự đặt Success bằng SQL.
- Link thanh toán có `vnp_ExpireDate` = thời điểm tạo + 2 phút (GMT+7), DB lưu UTC. Bấm lại khi chưa hết hạn nhận cùng giao dịch (không mở giao dịch thứ hai). Sau hết hạn có thể tạo giao dịch mới. Kết quả đến trễ qua IPN hợp lệ vẫn được ghi nhận để tránh mất dấu tiền; nếu thanh toán dư, Admin dùng hoàn toàn bộ giao dịch VNPay dư (không xác nhận thêm tiền).
- Không dùng thông tin đăng nhập, thẻ hoặc tiền thật để test sandbox. Để chạy production cần hợp đồng merchant, credentials, endpoint và cấu hình IPN thực tương ứng; xác nhận khả năng refund và giới hạn thời gian với VNPay.

## Nghiệp vụ
1. Staff xác nhận đơn, khách chọn VNPay hoặc tiền mặt. Các khoản chuyển khoản cũ vẫn có thể đối soát, không tạo mới.
2. Xác nhận đủ tiền thuê + cọc. Staff vào `/staff/contracts` → Đơn chờ nhận xe → Kiểm tra nhận xe, nhập số km, checklist, ảnh. Lưu biên bản xong mới hiển thị Giao xe & tạo hợp đồng tại Contracts hoặc Rentals. API contracts cũng yêu cầu có Pickup record.
3. Khách đang thuê chọn trả xe ở Profile, chọn ngày và giờ tương lai theo giờ Việt Nam (thứ Hai đến thứ Sáu, 08:00–17:00, UI chia 30 phút). API kiểm tra giờ và quyền sở hữu; lưu thời điểm UTC, không thay đổi ngày kết thúc đã đặt. Staff xem lịch hẹn tại Contracts.
4. Khi Staff hoàn tất trả xe, hệ thống lưu biên bản + trạng thái hợp đồng và đặt lịch hoàn cọc trong cùng DB transaction.
5. Cọc hoàn theo công thức `max(0, tiền cọc đã tách riêng - phí trả muộn - phí hư hỏng)`. Ví dụ tiền thuê 1.500.000, tiền cọc 300.000, phí 50.000 → hoàn 250.000 VND. Không hoàn tiền thuê đã sử dụng. Phần cọc không vượt khoản thanh toán VNPay hợp lệ còn lại; tiền mặt xử lý thủ công. Đơn cũ không có cọc tách riêng không tự hoàn.
6. Worker định kỳ gửi yêu cầu hoàn qua VNPay; `QueuedGateway` là chưa gửi, `PendingGateway` là đã claim để gửi/chưa xác minh, `Success` chỉ khi phản hồi có chữ ký xác minh. Timeout, crash hoặc phản hồi không rõ ràng không tự gửi lại; Admin đối soát khoản đó trong Thanh toán. Khi cấu hình thiếu, hàng đợi giữ nguyên. Không giả lập hoàn tiền thành công. Tiền về tài khoản khách tùy thời gian xử lý của VNPay/ngân hàng.
7. Nếu phí vượt cọc, không có tiền hoàn; phần phí vượt cọc được lưu trong biên bản (chưa bổ sung luồng thu phần vượt cọc).
8. Nếu đã nhận tiền dư do callback đến trễ, Admin có thể hoàn toàn bộ giao dịch Verified dư; khoản này không tính vào cọc hoàn.

## Checklist sandbox/manual
- Staff gọi POST contracts trước khi ghi nhận Pickup: 409. Đơn chưa xác nhận đủ tiền: pickup 409. Admin gọi pickup/create/return: 403. Lưu Pickup đủ ảnh + ODO, tạo hợp đồng được; thử lưu Pickup lần hai: 409.
- Khách gửi giờ ngoài khung, cuối tuần, quá khứ hoặc gửi thay đơn của người khác: không được. Chọn giờ hợp lệ: thấy lịch hẹn ở Staff. Khách chỉ yêu cầu, không tự hoàn tất.
- Kiểm tra URL VNPay có thời hạn 2 phút, hai lần nhấn trước hạn có cùng mã giao dịch; sau hạn tạo mã khác. IPN sai hash/số tiền/merchant không thay đổi DB. IPN hợp lệ chờ Admin; callback lặp không cộng tiền hai lần. Browser Return không cập nhật DB. Thử giao dịch hết hạn và giao dịch thành công sandbox.
- Hoàn trả xe có cọc và phí: kiểm tra một bản ghi Refund được giữ trong DB; restart worker, xem trạng thái thật trên merchant sandbox. Hai nhân viên hoàn cùng đơn không tạo hai khoản. Kiểm tra timeout không tự gửi lại. Reconcile chỉ sau khi đối soát portal; kiểm tra số tiền hoàn không vượt cọc. Thử cọc bằng 0, cash, phí lớn hơn cọc, đơn cũ và giao dịch VNPay dư.
- Kiểm tra giao diện Staff/Admin/User trên phiên bản mới và kiểm tra lại tài khoản với API bằng DB thử nghiệm.

Tham khảo chính thức: [VNPay PAY/IPN](https://sandbox.vnpayment.vn/apis/docs/thanh-toan-pay/pay.html), [Query và Refund](https://sandbox.vnpayment.vn/apis/docs/truy-van-hoan-tien/querydr%26refund.html).
