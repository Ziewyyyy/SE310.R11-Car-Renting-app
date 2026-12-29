# Quyết toán tiền gia hạn khi trả xe

- Khi duyệt gia hạn, cập nhật ngày trả và cộng ExtraAmount một lần vào Booking.TotalAmount. Không yêu cầu khách thanh toán trong thời gian đang thuê.
- Nhân viên được phân công lưu biên bản kiểm tra trả xe, phí trả muộn/hư hỏng và trạng thái xe dự kiến. Đơn vẫn ReturnRequested; xe chưa được giải phóng.
- Tổng quyết toán = Booking.TotalAmount (đã gồm gia hạn được duyệt) + phí trả muộn + phí hư hỏng. Tổng đã thu gồm các giao dịch Success, kể cả cọc. Khoản cần thu = max(0, tổng quyết toán - tổng đã thu); khoản cần hoàn = max(0, tổng đã thu - tổng quyết toán).
- Khách mở chi tiết đơn và tải lại để thấy khoản cần thanh toán; nhân viên phụ trách xác nhận tiền mặt, admin xác nhận chuyển khoản. Không tạo thêm giao dịch nếu đang chờ xác nhận hoặc đã đủ.
- Sau khi thanh toán đủ, nhân viên phụ trách bấm Hoàn tất trả xe tại Hợp đồng. Backend kiểm tra lại số dư và quyền trong transaction Serializable, rồi cập nhật xe, hợp đồng và đơn.
- Khoản cần hoàn được lưu cố định khi hoàn tất. Ghi nhận hoàn tiền qua chức năng thanh toán hiện có (không tự chuyển tiền). Báo cáo trừ nghĩa vụ hoàn tại thời điểm hoàn tất.
- Biên bản quyết toán đã lưu không chỉnh sửa trong luồng này. Cần xác minh phí trước khi lưu; giao dịch cũ đang chờ phải được đối soát trước khi lưu.
- Migration ReturnSettlement chỉ thêm ba cột nullable; dữ liệu lịch sử tiếp tục dùng công thức hoàn cọc cũ. Sao lưu và chạy dotnet ef database update tại CarRentalAPI trước khi chạy bản mới.

## Checklist kiểm thử thủ công (database thử nghiệm)

| Tình huống | Kỳ vọng |
|---|---|
| Thuê 1.000.000, cọc 200.000, đã trả 1.200.000; gia hạn 500.000 | Khi kiểm tra trả, thu 300.000, không hoàn; chưa thu thì không hoàn tất |
| Thuê 1.000.000, đã trả 1.200.000; gia hạn 100.000 | Không thu thêm, hoàn 100.000 |
| Thuê 1.000.000, đã trả 1.200.000; gia hạn 100.000, hư hỏng 150.000 | Thu thêm 50.000 |
| Gia hạn bị từ chối | Không cộng phí |
| Đã thanh toán gia hạn theo luồng cũ | Không thu lại |
| Giao dịch cũ đang Pending/Verified | Chặn lưu kiểm tra; đối soát trước |
| Nhân viên không phụ trách gọi API lưu kiểm tra / hoàn tất / xác nhận tiền mặt | 403 |
| Hai phiên thao tác đồng thời hoặc nhấn hoàn tất hai lần | Không tạo biên bản trùng hoặc hoàn tất lại; tải lại dữ liệu khi xung đột |
| Tiền mặt/chuyển khoản chưa xác nhận | Chưa thể hoàn tất |
| Hoàn tiền nhiều lần | Tổng tiền hoàn không vượt số hoàn đã chốt |
| Đơn đã hoàn tất trước migration | Giữ dữ liệu, công thức báo cáo lịch sử |
