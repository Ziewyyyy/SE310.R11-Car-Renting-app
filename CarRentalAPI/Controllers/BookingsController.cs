using CarRentalAPI.Data;
using CarRentalAPI.Models;
using CarRentalAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public record BookingCreateDto(Guid CarId, DateTime PickupDate, DateTime ReturnDate, string PickupTime = "09:00");
public record BookingStatusDto(string Status);
public record ReturnRequestDto(DateTimeOffset AppointmentAt);
public record ReturnCarDto(int Mileage, string? ConditionNotes, DateTime? ActualReturnDate, string CarStatus = "Available", decimal LateFee = 0, decimal DamageFee = 0);

[ApiController]
[Route("bookings")]
public partial class BookingsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly NotificationPublisher _publisher;
    private readonly PendingBookingExpiry _expiry;
    public BookingsController(AppDbContext db, NotificationPublisher publisher, PendingBookingExpiry expiry)
    {
        _db = db;
        _publisher = publisher;
        _expiry = expiry;
    }

    // Khách hàng tạo đơn; CustomerId luôn lấy từ JWT, không nhận từ client.
    [Authorize(Roles = UserRoles.Customer)]
    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(BookingDrivingLicense.MaxFileSize + 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = BookingDrivingLicense.MaxFileSize)]
    public async Task<IActionResult> Create([FromForm] BookingCreateDto dto, IFormFile? license)
    {
        var currentUserId = GetCurrentUserId();
        if (!currentUserId.HasValue) return Unauthorized();

        if (!TimeSpan.TryParse(dto.PickupTime, System.Globalization.CultureInfo.InvariantCulture, out var pickupTime) || pickupTime < TimeSpan.FromHours(8) || pickupTime > TimeSpan.FromHours(17))
            return BadRequest(new { message = "Giờ nhận xe phải từ 08:00 đến 17:00." });
        var from = Common.Utc(dto.PickupDate.Date);
        var to = Common.Utc(dto.ReturnDate.Date);
        var localPickup = DateTime.SpecifyKind(dto.PickupDate.Date + pickupTime, DateTimeKind.Unspecified);
        var pickupAppointmentUtc = new DateTimeOffset(localPickup, TimeSpan.FromHours(7)).UtcDateTime;
        if (to <= from) return BadRequest(new { message = "Ngày trả xe phải sau ngày nhận xe." });
        if (from.Date < DateTime.UtcNow.Date) return BadRequest(new { message = "Ngày nhận xe không thể ở quá khứ." });

        // Validate before opening the booking transaction; no partial booking on upload failure.
        var (document, licenseError) = await ReadDrivingLicenseAsync(license, HttpContext.RequestAborted);
        if (document is null) return BadRequest(new { message = licenseError });

        await using var tx = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var car = await _db.Cars.FirstOrDefaultAsync(c => c.Id == dto.CarId);
        if (car == null) return NotFound(new { message = "Không tìm thấy xe." });
        if (car.Status != "Available") return Conflict(new { message = "Xe hiện không sẵn sàng cho thuê." });

        var overlap = await BookingSchedule.OverlappingBookings(_db, from, to).AnyAsync(b => b.CarId == dto.CarId);
        if (overlap || await BookingSchedule.HasTestDriveAsync(_db, car.Id, pickupAppointmentUtc, to))
            return Conflict(new { message = "Xe đã có lịch thuê hoặc lái thử trong khoảng thời gian này." });

        var days = Math.Max(1, (int)Math.Ceiling((to - from).TotalDays));
        var rentalAmount = car.PricePerDay * days;
        var booking = new Booking
        {
            CustomerId = currentUserId.Value,
            CarId = dto.CarId,
            PickupDate = from,
            PickupAppointmentAt = pickupAppointmentUtc,
            ReturnDate = to,
            TotalAmount = rentalAmount,
            DepositAmount = Booking.CalculateDeposit(rentalAmount),
            Status = "Pending"
        };
        _db.Bookings.Add(booking);
        document.BookingId = booking.Id;
        _db.BookingDrivingLicenses.Add(document);
        _publisher.Add(booking.CustomerId, "booking", "Đã tiếp nhận đơn thuê", "Đơn thuê của bạn đã được ghi nhận và đang chờ xác nhận.");
        try
        {
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Lịch xe vừa thay đổi. Vui lòng chọn lại thời gian." });
        }

        return Created($"/bookings/{booking.Id}", new { booking.Id, booking.TotalAmount, booking.DepositAmount, booking.AmountDue, booking.Status, PendingExpiresAt = booking.CreatedAt.AddMinutes(_expiry.Minutes) });
    }

    // Khách hàng chỉ xem được đơn của chính mình.
    [Authorize(Roles = UserRoles.Customer)]
    [HttpGet("my")]
    public async Task<IActionResult> My()
    {
        var currentUserId = GetCurrentUserId();
        if (!currentUserId.HasValue) return Unauthorized();

        var expiryMinutes = _expiry.Minutes;
        var list = await _db.Bookings.AsNoTracking()
            .Where(b => b.CustomerId == currentUserId.Value)
            .OrderByDescending(b => b.CreatedAt)
            .Select(b => new
            {
                b.Id, b.PickupDate, b.ReturnDate, b.PickupAppointmentAt, b.ReturnAppointmentAt, b.TotalAmount, b.DepositAmount, AmountDue = b.TotalAmount + (b.DepositAmount ?? 0), b.Status, b.CreatedAt,
                PendingExpiresAt = b.Status == "Pending" && b.AssignedStaffId == null && !_db.Payments.Any(p => p.BookingId == b.Id)
                    ? (DateTime?)b.CreatedAt.AddMinutes(expiryMinutes) : null,
                ApprovedExtensionAmount = _db.RentalExtensions.Where(e => e.BookingId == b.Id && e.Status == "Approved").Sum(e => (decimal?)e.ExtraAmount) ?? 0m,
                ReturnFees = _db.CarHandoverRecords.Where(r => r.BookingId == b.Id && r.RecordType == "Return" && r.ReturnCarStatus != null)
                    .Select(r => (decimal?)(r.LateFee + r.DamageFee)).FirstOrDefault(),
                SettlementRefundAmount = _db.CarHandoverRecords.Where(r => r.BookingId == b.Id && r.RecordType == "Return" && r.ReturnCarStatus != null)
                    .Select(r => r.SettlementRefundAmount).FirstOrDefault(),
                PaidAmount = _db.Payments.Where(p => p.BookingId == b.Id && p.Status == "Success").Sum(p => (decimal?)p.Amount) ?? 0m,
                HasPendingPayment = _db.Payments.Any(p => p.BookingId == b.Id && (p.Status == "Pending" || p.Status == "Verified")),
                b.AssignedStaffId, AssignedStaffName = _db.Users.Where(u => u.Id == b.AssignedStaffId).Select(u => u.FullName).FirstOrDefault(),
                CarId = b.CarId, CarName = b.Car.Name, LicensePlate = b.Car.LicensePlate,
                CustomerName = b.Customer.FullName, CustomerPhone = b.Customer.Phone,
                CustomerEmail = b.Customer.Email,
                PickupMileage = _db.CarHandoverRecords.Where(r => r.BookingId == b.Id && r.RecordType == "Pickup")
                    .OrderBy(r => r.RecordedAt).ThenBy(r => r.Id).Select(r => (int?)r.Mileage).FirstOrDefault(),
                ReturnMileage = _db.CarHandoverRecords.Where(r => r.BookingId == b.Id && r.RecordType == "Return")
                    .OrderByDescending(r => r.RecordedAt).ThenBy(r => r.Id).Select(r => (int?)r.Mileage).FirstOrDefault(),
                PrimaryImage = _db.CarImages.Where(i => i.CarId == b.CarId)
                    .OrderByDescending(i => i.IsPrimary).Select(i => i.Url).FirstOrDefault()
            }).ToListAsync();
        return Ok(list);
    }

    // Danh sách dành cho nhân viên/quản trị.
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status)
    {
        var query = BookingAccess.VisibleTo(_db.Bookings.AsNoTracking(), User, includePending: true);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(b => b.Status == status);
        var expiryMinutes = _expiry.Minutes;
        var list = await query.OrderByDescending(b => b.CreatedAt)
            .Select(b => new
            {
                b.Id, b.PickupDate, b.ReturnDate, b.PickupAppointmentAt, b.ReturnAppointmentAt, b.TotalAmount, b.DepositAmount, AmountDue = b.TotalAmount + (b.DepositAmount ?? 0), b.Status, b.CreatedAt,
                PendingExpiresAt = b.Status == "Pending" && b.AssignedStaffId == null && !_db.Payments.Any(p => p.BookingId == b.Id)
                    ? (DateTime?)b.CreatedAt.AddMinutes(expiryMinutes) : null,
                ApprovedExtensionAmount = _db.RentalExtensions.Where(e => e.BookingId == b.Id && e.Status == "Approved").Sum(e => (decimal?)e.ExtraAmount) ?? 0m,
                ReturnFees = _db.CarHandoverRecords.Where(r => r.BookingId == b.Id && r.RecordType == "Return" && r.ReturnCarStatus != null)
                    .Select(r => (decimal?)(r.LateFee + r.DamageFee)).FirstOrDefault(),
                SettlementRefundAmount = _db.CarHandoverRecords.Where(r => r.BookingId == b.Id && r.RecordType == "Return" && r.ReturnCarStatus != null)
                    .Select(r => r.SettlementRefundAmount).FirstOrDefault(),
                PaidAmount = _db.Payments.Where(p => p.BookingId == b.Id && p.Status == "Success").Sum(p => (decimal?)p.Amount) ?? 0m,
                HasPendingPayment = _db.Payments.Any(p => p.BookingId == b.Id && (p.Status == "Pending" || p.Status == "Verified")),
                b.AssignedStaffId, AssignedStaffName = _db.Users.Where(u => u.Id == b.AssignedStaffId).Select(u => u.FullName).FirstOrDefault(),
                CanAssignStaff = b.Status != "Pending" && b.Status != "Cancelled" &&
                    (b.AssignedStaffId == null || _db.Users.Any(u => u.Id == b.AssignedStaffId && u.IsDisabled)),
                CustomerId = b.CustomerId, CustomerName = b.Customer.FullName,
                Phone = b.Customer.Phone, Email = b.Customer.Email,
                CarId = b.CarId, CarName = b.Car.Name, PlateNumber = b.Car.LicensePlate, CarMileage = b.Car.Mileage,
                PrimaryImage = _db.CarImages.Where(i => i.CarId == b.CarId)
                    .OrderByDescending(i => i.IsPrimary).Select(i => i.Url).FirstOrDefault(),
                HasPaidInFull = (_db.Payments.Where(p => p.BookingId == b.Id && p.Status == "Success").Sum(p => (decimal?)p.Amount) ?? 0m) >= b.TotalAmount + (b.DepositAmount ?? 0m),
                HasPickupRecord = _db.CarHandoverRecords.Any(r => r.BookingId == b.Id && r.RecordType == "Pickup"),
                HasContractDraft = _db.BookingContractDocuments.Any(d => d.BookingId == b.Id),
                HasSignedContract = _db.BookingContractDocuments.Any(d => d.BookingId == b.Id && d.UploadedAt != null),
                HasDrivingLicense = _db.BookingDrivingLicenses.Any(d => d.BookingId == b.Id),
                HasReturnRecord = _db.CarHandoverRecords.Any(r => r.BookingId == b.Id && r.RecordType == "Return")
            }).ToListAsync();
        return Ok(list);
    }

    // Nhân viên xác nhận đơn thuê; chỉ tạo hợp đồng sau khi thanh toán và bàn giao.
    [Authorize(Roles = UserRoles.Staff)]
    [HttpPost("{id:guid}/confirm")]
    public Task<IActionResult> ConfirmBooking(Guid id) => ChangePendingStatusAsync(id, "Confirmed");

    // Nhân viên chỉ được chuyển Pending sang Confirmed hoặc Cancelled.
    [Authorize(Roles = UserRoles.Staff)]
    [HttpPatch("{id:guid}/status")]
    public Task<IActionResult> UpdateStatus(Guid id, BookingStatusDto dto)
    {
        if (dto.Status is not ("Confirmed" or "Cancelled"))
            return Task.FromResult<IActionResult>(BadRequest(new { message = "Trạng thái chỉ được là Confirmed hoặc Cancelled." }));

        return ChangePendingStatusAsync(id, dto.Status);
    }

    // Kiểm tra lịch, cập nhật trạng thái và tạo thông báo trong cùng một transaction.
    private async Task<IActionResult> ChangePendingStatusAsync(Guid id, string status)
    {
        if (GetCurrentUserId() is not Guid staffId) return Unauthorized();
        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            var booking = await _db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id);
            if (booking == null) return NotFound(new { message = "Không tìm thấy đơn thuê." });
            if (booking.Status != "Pending" || booking.AssignedStaffId != null)
                return Conflict(new { message = "Chỉ đơn đang Chờ xác nhận mới được xử lý." });

            if (status == "Confirmed")
            {
                var overlap = await BookingSchedule.OverlappingBookings(_db, booking.PickupDate, booking.ReturnDate, includePending: false)
                    .AnyAsync(b => b.Id != id && b.CarId == booking.CarId);
                // A booking stores the calendar pickup day separately from its exact
                // pickup appointment. Use the appointment when checking test drives;
                // otherwise a 09:00 test drive incorrectly blocks a 10:00 pickup.
                var actualPickupStart = booking.PickupAppointmentAt ?? booking.PickupDate;
                if (overlap || await BookingSchedule.HasTestDriveAsync(_db, booking.CarId, actualPickupStart, booking.ReturnDate))
                    return Conflict(new { message = "Xe đã có đơn thuê hoặc lịch lái thử được xác nhận trùng thời gian." });
            }

            // Recheck the deadline at the conditional write.
            var cutoff = _expiry.Cutoff(DateTime.UtcNow);
            var changed = await _db.Bookings.Where(b => b.Id == id && b.Status == "Pending" && b.AssignedStaffId == null &&
                    (status != "Confirmed" || b.CreatedAt > cutoff || _db.Payments.Any(p => p.BookingId == b.Id)))
                .ExecuteUpdateAsync(setters => setters.SetProperty(b => b.Status, status)
                    .SetProperty(b => b.AssignedStaffId, status == "Confirmed" ? (Guid?)staffId : null));
            if (changed == 0)
                return Conflict(new { message = "Đơn đã hết hạn hoặc trạng thái vừa thay đổi. Vui lòng tải lại." });

            if (status == "Confirmed")
            {
                await BookingAccess.SyncTicketsAsync(_db, id, booking.CustomerId, staffId);
                _db.AuditLogs.Add(new AuditLog { ActorId = staffId, Action = "ConfirmAndAssign", EntityName = nameof(Booking), EntityId = id.ToString() });
                _publisher.Add(booking.CustomerId, "booking", "Đơn thuê đã được xác nhận", "Đơn thuê của bạn đã được xác nhận. Nhân viên xác nhận sẽ phụ trách đơn và hỗ trợ bạn.");
            }
            else
            {
                await BookingAccess.ReleaseUnassignedTicketsAsync(_db, id);
                _publisher.Add(booking.CustomerId, "booking", "Đơn thuê bị từ chối", "Đơn thuê của bạn đã bị từ chối.");
            }

            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
            return Ok(new { booking.Id, Status = status, message = status == "Confirmed" ? "Đã xác nhận đơn thuê." : "Đã từ chối đơn thuê." });
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Đơn thuê hoặc lịch xe vừa thay đổi. Vui lòng tải lại và thử lại." });
        }
    }

    [Authorize(Roles = UserRoles.Customer)]
    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> CancelOwnBooking(Guid id)
    {
        if (GetCurrentUserId() is not Guid userId) return Unauthorized();

        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            var ownedBooking = _db.Bookings.Where(b => b.Id == id && b.CustomerId == userId);
            var changed = await ownedBooking
                .Where(b => b.Status == "Pending" && !_db.Payments.Any(p => p.BookingId == id))
                .ExecuteUpdateAsync(setters => setters.SetProperty(b => b.Status, "Cancelled"));
            if (changed == 0)
            {
                if (!await ownedBooking.AnyAsync()) return NotFound();
                return Conflict(new { message = "Chỉ có thể tự hủy đơn đang chờ xác nhận và chưa phát sinh thanh toán." });
            }

            await BookingAccess.ReleaseUnassignedTicketsAsync(_db, id);
            _publisher.Add(userId, "booking", "Đã hủy đơn thuê", $"Bạn đã hủy đơn thuê {id}.");
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
            return NoContent();
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Đơn thuê vừa thay đổi. Vui lòng tải lại." });
        }
    }

    // Khách hàng gửi yêu cầu trả xe; chỉ thay đổi trạng thái, không tự hoàn tất hợp đồng.
    [Authorize(Roles = UserRoles.Customer)]
    [HttpPost("{id:guid}/return-request")]
    public async Task<IActionResult> RequestReturn(Guid id, ReturnRequestDto dto)
    {
        var userId = GetCurrentUserId();
        if (!userId.HasValue) return Unauthorized();
        await using var tx = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var booking = await _db.Bookings.FirstOrDefaultAsync(b => b.Id == id && b.CustomerId == userId.Value);
        if (booking == null) return NotFound(new { message = "Không tìm thấy đơn thuê của bạn." });
        if (booking.Status == "ReturnRequested")
            return Conflict(new { message = "Bạn đã gửi yêu cầu trả xe. Vui lòng chờ nhân viên." });
        if (booking.Status is not ("Active" or "InProgress"))
            return Conflict(new { message = "Chỉ đơn đang thuê mới được yêu cầu trả xe." });
        var appointment = dto.AppointmentAt.UtcDateTime;
        var local = appointment.AddHours(7);
        if (local.Date < booking.PickupDate.AddHours(7).Date || local.Date > booking.ReturnDate.AddHours(7).Date)
            return BadRequest(new { message = "Ngày trả xe phải nằm trong thời gian thuê theo hợp đồng." });
        if (appointment <= DateTime.UtcNow ||
            local.TimeOfDay < TimeSpan.FromHours(8) ||
            local.TimeOfDay > TimeSpan.FromHours(17))
        {
            return BadRequest(new
            {
                message = "Chọn thời điểm trong tương lai, từ 08:00 đến 17:00, tất cả các ngày trong tuần (giờ Việt Nam)."
            });
        }
        var contractActive = await _db.Contracts.AnyAsync(c => c.BookingId == id && c.Status == "Active");
        if (!contractActive) return Conflict(new { message = "Đơn thuê chưa có hợp đồng đang hiệu lực." });
        booking.ReturnAppointmentAt = appointment;
        booking.Status = "ReturnRequested";
        _publisher.Add(booking.CustomerId, "booking", "Đã gửi yêu cầu trả xe", $"Yêu cầu trả xe cho đơn {booking.Id}: {local:dd/MM/yyyy HH:mm} (giờ Việt Nam).");
        var admins = await _publisher.AdminIdsAsync();
        foreach (var adminId in admins) _publisher.Add(adminId, "booking", "Có yêu cầu trả xe mới", $"Đơn thuê {booking.Id} hẹn trả lúc {local:dd/MM/yyyy HH:mm} (giờ Việt Nam).");
        await _db.SaveChangesAsync();
        await tx.CommitAsync();

        return Ok(new { booking.Id, booking.Status, booking.ReturnAppointmentAt, message = "Đã gửi yêu cầu trả xe đến nhân viên." });
    }

    // Admin/Staff ghi nhận trả xe. Thực hiện một lần, cập nhật đơn, hợp đồng và biên bản trong transaction.
    [Authorize(Roles = UserRoles.Staff)]
    [HttpPost("{id:guid}/return")]
    public Task<IActionResult> ReturnCar(Guid id, ReturnCarDto dto) => InspectReturnAsync(id, dto, []);

    private async Task<IActionResult> InspectReturnAsync(Guid id, ReturnCarDto dto, List<HandoverPhoto> photos)
    {
        if (!ValidFee(dto.LateFee) || !ValidFee(dto.DamageFee))
            return BadRequest(new { message = "Phí phải là số nguyên VND từ 0 đến 1 tỷ." });
        if (dto.CarStatus is not ("Available" or "Maintenance" or "Damaged"))
            return BadRequest(new { message = "Tình trạng xe sau trả không hợp lệ." });
        if (dto.Mileage < 0) return BadRequest(new { message = "Số km không hợp lệ." });
        if (dto.ConditionNotes?.Length > 2000) return BadRequest(new { message = "Ghi chú tối đa 2000 ký tự." });
        var returnedAt = dto.ActualReturnDate.HasValue ? Common.Utc(dto.ActualReturnDate.Value) : DateTime.UtcNow;
        if (returnedAt > DateTime.UtcNow.AddMinutes(5)) return BadRequest(new { message = "Thời điểm trả xe không thể ở tương lai." });
        var staffId = GetCurrentUserId();
        if (!staffId.HasValue) return Unauthorized();

        await using var tx = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            var booking = await _db.Bookings.Include(b => b.Car).FirstOrDefaultAsync(b => b.Id == id);
            if (booking == null) return NotFound(new { message = "Không tìm thấy đơn thuê." });
            if (!BookingAccess.IsAssigned(booking, User)) return Forbid();
            if (booking.Status != "ReturnRequested")
                return Conflict(new { message = "Chỉ hoàn tất trả xe sau khi khách hàng gửi yêu cầu trả xe." });
            var actualPickup = await _db.CarHandoverRecords
                .Where(record => record.BookingId == id && record.RecordType == "Pickup")
                .MinAsync(record => (DateTime?)record.RecordedAt);
            if (returnedAt < (actualPickup ?? booking.PickupDate))
            {
                var message = actualPickup.HasValue
                    ? "Giờ trả thực tế trước giờ nhận trong biên bản bàn giao."
                    : "Chưa đến giờ nhận xe dự kiến. Nếu đã giao xe sớm, hãy lưu biên bản nhận xe trước khi hoàn tất trả xe.";
                return BadRequest(new { message });
            }
            var pickupMileage = await _db.CarHandoverRecords
                .Where(r => r.BookingId == id && r.RecordType == "Pickup")
                .MaxAsync(r => (int?)r.Mileage);
            if (pickupMileage.HasValue && dto.Mileage < pickupMileage.Value)
                return BadRequest(new { message = "Số km khi trả không được nhỏ hơn số km trong biên bản nhận xe." });
            if (dto.Mileage < booking.Car.Mileage)
                return BadRequest(new { message = "Số km khi trả không được nhỏ hơn số km hiện tại của xe." });
            if (await _db.CarHandoverRecords.AnyAsync(r => r.BookingId == id && r.RecordType == "Return"))
                return Conflict(new { message = "Đơn đã có biên bản trả xe." });
            var contract = await _db.Contracts.FirstOrDefaultAsync(c => c.BookingId == id);
            if (contract == null || contract.Status != "Active")
                return Conflict(new { message = "Không tìm thấy hợp đồng đang hiệu lực." });

            // Resolve older pending installments first: do not silently cancel a payment
            // that the customer may already have transferred.
            if (await _db.Payments.AnyAsync(p => p.BookingId == id && (p.Status == "Pending" || p.Status == "Verified")))
                return Conflict(new { message = "Cần đối soát giao dịch đang chờ xác nhận trước khi lập quyết toán." });

            var paid = await PaymentAccounting.PaidAsync(_db, id);
            var record = new CarHandoverRecord
            {
                BookingId = id, StaffId = staffId.Value, RecordType = "Return", RecordedAt = returnedAt,
                Mileage = dto.Mileage, ConditionNotes = dto.ConditionNotes?.Trim() ?? "",
                LateFee = dto.LateFee, DamageFee = dto.DamageFee, ReturnCarStatus = dto.CarStatus
            };
            AddHandover(record, photos);
            var settlement = ReturnSettlement.Calculate(booking.TotalAmount, record.LateFee + record.DamageFee, paid);
            _publisher.Add(booking.CustomerId, "booking", "Đã lập quyết toán trả xe",
                $"Cần thanh toán thêm {settlement.ToCollect:N0} VND; dự kiến hoàn {settlement.ToRefund:N0} VND. Vui lòng xem chi tiết đơn.");
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            return Ok(new { booking.Id, booking.Status, settlement.ToCollect, settlement.ToRefund, message = "Đã lưu kiểm tra trả xe. Vui lòng quyết toán trước khi hoàn tất." });
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Đơn thuê vừa thay đổi. Hãy tải lại trước khi thử lại." });
        }
    }

    [Authorize(Roles = UserRoles.Staff)]
    [HttpPost("{id:guid}/complete-return")]
    public async Task<IActionResult> CompleteReturn(Guid id)
    {
        if (GetCurrentUserId() is not Guid staffId) return Unauthorized();
        await using var tx = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            var booking = await _db.Bookings.Include(b => b.Car).SingleOrDefaultAsync(b => b.Id == id);
            if (booking is null) return NotFound();
            if (!BookingAccess.IsAssigned(booking, User)) return Forbid();
            if (booking.Status != "ReturnRequested") return Conflict(new { message = "Đơn không còn chờ trả xe." });
            var record = await _db.CarHandoverRecords.SingleOrDefaultAsync(r => r.BookingId == id && r.RecordType == "Return" && r.ReturnCarStatus != null);
            if (record is null || record.SettlementCompletedAt != null)
                return Conflict(new { message = "Phải lưu biên bản kiểm tra trả xe trước." });
            var contract = await _db.Contracts.SingleOrDefaultAsync(c => c.BookingId == id && c.Status == "Active");
            if (contract is null) return Conflict(new { message = "Không tìm thấy hợp đồng đang hiệu lực." });
            if (await _db.Payments.AnyAsync(p => p.BookingId == id && (p.Status == "Pending" || p.Status == "Verified")))
                return Conflict(new { message = "Còn giao dịch chờ xác nhận." });

            var paid = await PaymentAccounting.PaidAsync(_db, id);
            var settlement = ReturnSettlement.Calculate(booking.TotalAmount, record.LateFee + record.DamageFee, paid);
            if (settlement.ToCollect > 0)
                return Conflict(new { message = $"Còn phải thu {settlement.ToCollect:N0} VND trước khi hoàn tất." });

            record.SettlementRefundAmount = settlement.ToRefund;
            record.SettlementCompletedAt = DateTime.UtcNow;
            booking.ActualReturnDate = record.RecordedAt;
            booking.Status = "Completed";
            contract.Status = "Completed";
            booking.Car.Mileage = Math.Max(booking.Car.Mileage, record.Mileage);
            var otherActive = await _db.Bookings.AnyAsync(b => b.Id != id && b.CarId == booking.CarId &&
                BookingSchedule.ActiveRentalStatuses.Contains(b.Status));
            if (!otherActive) await CarStatusService.ApplyAsync(booking.Car, _publisher, record.ReturnCarStatus!);
            _db.AuditLogs.Add(new AuditLog { ActorId = staffId, Action = "CompleteReturnSettlement", EntityName = nameof(Booking), EntityId = id.ToString() });
            _publisher.Add(booking.CustomerId, "booking", "Đã hoàn tất trả xe",
                $"Đơn {booking.Id} đã hoàn tất. Số tiền cần hoàn lại {settlement.ToRefund:N0} VND (nếu có, chờ ghi nhận hoàn tiền).");
            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            return Ok(new { booking.Id, booking.Status, settlement.ToRefund, message = "Đã hoàn tất quyết toán trả xe." });
        }
        catch (Exception ex) when (DatabaseConflicts.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Đơn thuê vừa thay đổi. Vui lòng tải lại." });
        }
    }

    private Guid? GetCurrentUserId() => Common.UserId(User);
}


