# Luồng hợp đồng giấy (RENTO)

Mẫu Word dựa trên file mẫu người dùng cung cấp. Hệ thống giữ bố cục, điều chỉnh mục bên thuê cá nhân, giá theo ngày và số điều. Đây không phải mẫu đã được thẩm định pháp lý; trước triển khai thực tế cần kiểm tra lại điều khoản thuế, nghĩa vụ, thông tin bên cho thuê và cách quyết toán. CCCD, số khung/số máy, thông tin bên cho thuê chưa có trong dữ liệu cần điền thủ công trước khi ký.

## Triển khai
Chạy `dotnet ef database update` tại CarRentalAPI rồi chạy lại API và FE. Không xóa dữ liệu cũ. Bảng BookingContractDocuments lưu nháp PDF và bản ký PDF theo BookingId. Sao lưu DB và hạn chế quyền truy cập vì hợp đồng chứa thông tin cá nhân. Không lưu file ký trong wwwroot. Bản đã ký không được ghi đè; quy trình chỉnh sửa hợp đồng đã ký chưa được triển khai.

## Thao tác
1. Staff xác nhận đơn; Admin xác nhận thanh toán online, Staff xác nhận tiền mặt theo luồng sẵn có.
2. Staff lưu kiểm tra nhận xe tại /staff/contracts.
3. Xuất PDF; hệ thống tự điền thông tin đơn thuê và giữ nháp bất biến. Nhân viên hoàn thành các mục còn thiếu, in/ký cùng khách, scan hoặc xuất bản PDF đã ký.
4. Chọn PDF tối đa 10 MB, xác nhận hai bên đã ký, tải lên. Máy chủ kiểm tra định dạng cơ bản, không xác minh chữ ký số hoặc nội dung pháp lý.
5. Staff giao xe; API kiểm tra lại thanh toán, biên bản, bản PDF, tình trạng xe trong giao dịch. Đơn và hợp đồng chuyển Active, xe Rented.
6. Admin /admin/contracts xem/tải nháp và PDF; Staff có thêm thao tác nghiệp vụ. Các hợp đồng lịch sử không có PDF được đánh dấu rõ, vẫn trả xe như trước.

## Ma trận kiểm thử thủ công
- Chưa thanh toán hoặc chưa có biên bản: POST export và POST contracts phải bị từ chối.
- Có biên bản nhưng chưa xuất PDF: POST signed bị từ chối.
- Xuất PDF: mở tệp, so sánh mã, khách, xe, giờ, tổng tiền và cọc với đơn.
- Xuất lần hai: cùng mã và nội dung PDF, không tạo thêm bản ghi.
- Upload PNG đổi tên .pdf, PDF quá 10 MB hoặc chưa xác nhận ký: bị từ chối.
- Upload PDF hợp lệ: trạng thái chờ giao xe, trước giao xe Booking còn Confirmed và Car còn Available.
- POST contracts trước upload: bị từ chối, sau upload: giao xe thành công; gọi lần hai không tạo thêm hợp đồng.
- Admin chỉ tải PDF nháp/PDF đã ký; không được POST export, signed, contracts; Customer không truy cập endpoint tài liệu của nhân viên.
- Hai staff cùng thao tác: không ghi đè PDF đã ký hoặc tạo trùng hợp đồng. Tải lại nếu xung đột.
- Hợp đồng cũ vẫn hiển thị và cho phép xử lý trả xe.

## PDF trực tiếp
Cài LibreOffice Writer trên máy chạy API (Windows: `winget install --id TheDocumentFoundation.LibreOffice -e`; Linux: cài libreoffice-writer). Nếu không dùng đường dẫn mặc định, đặt biến môi trường RENTO_SOFFICE_PATH tới soffice.exe hoặc soffice rồi khởi động lại API. Cài font hỗ trợ tiếng Việt và font của mẫu. Mẫu DOCX vẫn là nguồn bố cục nội bộ; API chuyển thành PDF trước khi tải. Nháp cũ DOCX được chuyển khi tải, không ghi đè bản ký. Không cần migration. Các trường thiếu có thể điền tay trên bản in trước khi ký. Kiểm tra lỗi 503 khi thiếu LibreOffice, PDF mở được, dấu tiếng Việt và bố cục trước khi merge.
