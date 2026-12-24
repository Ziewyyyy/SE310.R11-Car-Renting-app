using System.Net;
using System.Security.Cryptography;
using System.Text;
using CarRentalAPI.Data;
using CarRentalAPI.Models;
using CarRentalAPI.Services;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Controllers;

public record PaymentCreateDto(Guid BookingId, string Method, bool PayFull);
public record RecordRefundDto(decimal Amount, string Reference, string Reason);

[ApiController]
[Route("payments")]
public partial class PaymentsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IConfiguration _cfg;
    private readonly NotificationPublisher _publisher;
    public PaymentsController(AppDbContext db, IConfiguration cfg, NotificationPublisher publisher) { _db = db; _cfg = cfg; _publisher = publisher; }

    // GET /payments?status=  (Staff, Admin) - kiểm tra giao dịch
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status)
    {
        var now = DateTime.UtcNow;
        var q = from p in _db.Payments.AsNoTracking()
                join b in _db.Bookings on p.BookingId equals b.Id
                where status == null || (status == "Expired" ? (p.Status == "Expired" || (p.Status == "Pending" && p.Method == "VNPay" && p.VnPayExpiresAt <= now)) : p.Status == status && !(status == "Pending" && p.Method == "VNPay" && p.VnPayExpiresAt <= now))
                orderby p.PaidAt descending
                select new
                {
                    p.Id, p.ContractId, p.BookingId, p.Amount, p.PaidAt, p.Method, Status = p.Status == "Pending" && p.Method == "VNPay" && p.VnPayExpiresAt <= now ? "Expired" : p.Status, p.TransactionCode, p.VnPayExpiresAt,
                    CustomerName = b.Customer.FullName, BookingStatus = b.Status,
                    CanRefundViaVnPay = p.Method == "VNPay" && p.VnPayCreatedDate != null,
                    CanRefundOverpayment = p.Method == "VNPay" && p.Status == "Verified" &&
                        (b.Status == "Cancelled" || (_db.Payments.Where(x => x.BookingId == b.Id && x.Status == "Success")
                            .Sum(x => (decimal?)x.Amount) ?? 0m) + p.Amount > b.TotalAmount + (b.DepositAmount ?? 0m)),
                    QueuedGatewayRefund = _db.Refunds.Any(r => r.PaymentId == p.Id && r.Status == "QueuedGateway"),
                    PendingGatewayRefundId = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "PendingGateway")
                        .Select(r => (Guid?)r.Id).FirstOrDefault(),
                    PendingGatewayRefundReference = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "PendingGateway")
                        .Select(r => r.Reference).FirstOrDefault(),
                    PendingGatewayRefundAmount = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "PendingGateway")
                        .Select(r => (decimal?)r.Amount).FirstOrDefault(),
                    RefundedAmount = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "Success")
                        .Sum(r => (decimal?)r.Amount) ?? 0m
                };
        return Ok(await q.ToListAsync());
    }

    [Authorize(Roles = UserRoles.Customer)]
    [HttpGet("my")]
    public async Task<IActionResult> My()
    {
        var currentUserId = GetCurrentUserId();
        if (currentUserId is null) return Unauthorized();
        var now = DateTime.UtcNow;
        var q = from p in _db.Payments.AsNoTracking()
                join b in _db.Bookings on p.BookingId equals b.Id
                where b.CustomerId == currentUserId.Value
                orderby p.PaidAt descending
                select new
                {
                    p.Id, p.ContractId, p.BookingId, p.Amount, p.PaidAt, p.Method, Status = p.Status == "Pending" && p.Method == "VNPay" && p.VnPayExpiresAt <= now ? "Expired" : p.Status, p.TransactionCode, p.VnPayExpiresAt,
                    CarName = b.Car.Name,
                    QueuedGatewayRefund = _db.Refunds.Any(r => r.PaymentId == p.Id && r.Status == "QueuedGateway"),
                    PendingGatewayRefundId = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "PendingGateway").Select(r => (Guid?)r.Id).FirstOrDefault(),
                    RefundedAmount = _db.Refunds.Where(r => r.PaymentId == p.Id && r.Status == "Success")
                        .Sum(r => (decimal?)r.Amount) ?? 0m
                };
        return Ok(await q.ToListAsync());
    }

    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpPost("{id:guid}/refunds")]
    public async Task<IActionResult> RecordRefund(Guid id, RecordRefundDto input)
    {
        if (GetCurrentUserId() is not Guid actor) return Unauthorized();
        var reference = input.Reference.Trim().ToUpperInvariant();
        var reason = input.Reason.Trim();
        if (input.Amount <= 0 || decimal.Truncate(input.Amount) != input.Amount ||
            reference.Length is < 3 or > 100 || reason.Length is < 3 or > 500)
            return BadRequest(new { message = "Nhập số tiền nguyên dương, mã chứng từ và lý do hoàn tiền." });

        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
            var payment = await _db.Payments.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id);
            if (payment is null) return NotFound();
            if (payment.Method == "Cash" ? !User.IsInRole(UserRoles.Staff) : !User.IsInRole(UserRoles.Admin))
                return Forbid();
            var booking = await _db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == payment.BookingId);
            if (payment.Status != "Success" || booking?.Status is not ("Completed" or "Cancelled"))
                return Conflict(new { message = "Chỉ ghi hoàn tiền cho giao dịch đã thu của đơn đã kết thúc." });

            if (await _db.Refunds.AnyAsync(r => r.PaymentId == id && (r.Status == "PendingGateway" || r.Status == "QueuedGateway")))
                return Conflict(new { message = "Yêu cầu VNPay đang chờ đối soát." });
            var refunded = await _db.Refunds.Where(r => r.PaymentId == id && r.Status == "Success")
                .SumAsync(r => (decimal?)r.Amount) ?? 0m;
            if (input.Amount > payment.Amount - refunded || input.Amount > await VnPayAutoRefund.RemainingSettlementAsync(_db, booking))
                return Conflict(new { message = "Số tiền hoàn vượt phần tiền đã thu còn lại." });

            var refund = new Refund
            {
                PaymentId = id, Amount = input.Amount, Reason = reason, Reference = reference, Status = "Success"
            };
            _db.Refunds.Add(refund);
            _db.AuditLogs.Add(new AuditLog { ActorId = actor, Action = "RecordRefund", EntityName = nameof(Refund), EntityId = refund.Id.ToString() });
            _publisher.Add(booking.CustomerId, "payment", "Đã ghi nhận hoàn tiền",
                $"Đã ghi nhận hoàn {input.Amount:N0} VND cho đơn {booking.Id}.");
            await _db.SaveChangesAsync();
            await transaction.CommitAsync();
            return Ok(new { refund.Id });
        }
        catch (Exception ex) when (BookingSchedule.IsSerializationFailure(ex) ||
            ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(new { message = "Mã chứng từ đã được ghi nhận hoặc giao dịch vừa thay đổi." });
        }
    }

    // Xác nhận thủ công tiền mặt / chuyển khoản
    [Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]
    [HttpPatch("{id:guid}/confirm")]
    public async Task<IActionResult> Confirm(Guid id)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var p = await _db.Payments.FindAsync(id);
        if (p == null) return NotFound(new { message = "Không tìm thấy giao dịch." });
        if (p.Method == "Cash" ? !User.IsInRole(UserRoles.Staff) : !User.IsInRole(UserRoles.Admin))
            return Forbid();
        if (!((p.Method is "Cash" or "BankTransfer") && p.Status == "Pending") &&
            !(p.Method == "VNPay" && p.Status == "Verified"))
            return BadRequest(new { message = "Giao dịch không ở trạng thái có thể xác nhận." });
        var booking = await _db.Bookings.FindAsync(p.BookingId);
        if (booking == null || booking.Status == "Cancelled")
            return BadRequest(new { message = "Đơn thuê không hợp lệ." });
        if (await _db.Refunds.AnyAsync(r => r.PaymentId == p.Id && (r.Status == "PendingGateway" || r.Status == "QueuedGateway" || r.Status == "Success")))
            return Conflict(new { message = "Giao dịch đã có yêu cầu hoàn tiền." });
        if (await PaidAsync(p.BookingId) + p.Amount > booking.AmountDue)
            return BadRequest(new { message = "Số tiền vượt quá tổng đơn." });
        p.Status = "Success";
        p.PaidAt ??= DateTime.UtcNow;
        _publisher.Add(booking.CustomerId, "payment", "Thanh toán thành công", $"Đã xác nhận giao dịch {p.Id} với số tiền {p.Amount:N0} VND.");
        await _db.SaveChangesAsync();

        await transaction.CommitAsync();
        return Ok(new { p.Id, p.Status });
    }

    // POST /payments - khách thanh toán đơn đã được xác nhận
    [Authorize(Roles = UserRoles.Customer)]
    [HttpPost]
    public async Task<IActionResult> Create(PaymentCreateDto dto)
    {
        if (dto.Method is not ("VNPay" or "Cash"))
            return BadRequest(new { message = "Phương thức không hợp lệ." });
        await using var tx = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
        var booking = await _db.Bookings.FindAsync(dto.BookingId);
        var currentUserId = GetCurrentUserId();
        if (booking == null || currentUserId is null || booking.CustomerId != currentUserId.Value)
            return NotFound(new { message = "Không tìm thấy đơn thuê." });
        if (booking.Status is not ("Confirmed" or "Active" or "InProgress" or "ReturnRequested"))
            return BadRequest(new { message = "Đơn chưa được xác nhận hoặc đã kết thúc." });

        var tmn = _cfg["VNPay:TmnCode"] ?? ""; var secret = _cfg["VNPay:HashSecret"] ?? "";
        var baseUrl = _cfg["VNPay:BaseUrl"] ?? ""; var returnUrl = _cfg["VNPay:ReturnUrl"] ?? "";
        if (dto.Method == "VNPay" && (tmn == "" || secret == "" || baseUrl == "" || returnUrl == ""))
            return StatusCode(500, new { message = "Chưa cấu hình VNPay." });
        var now = DateTime.UtcNow;
        var vnNow = now.AddHours(7);
        // Existing pre-upgrade attempts had a 15 minute expiry, so honor that window.
        var legacyCutoff = vnNow.AddMinutes(-15).ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var attempts = await _db.Payments.Where(x => x.BookingId == booking.Id && x.Status == "Pending").ToListAsync();
        var live = attempts.FirstOrDefault(x => x.Method == "VNPay" &&
            (x.VnPayExpiresAt.HasValue ? x.VnPayExpiresAt.Value > now :
                string.CompareOrdinal(x.VnPayCreatedDate, legacyCutoff) > 0));
        if (await _db.Payments.AnyAsync(x => x.BookingId == booking.Id && x.Status == "Verified") ||
            attempts.Any(x => x.Method != "VNPay"))
            return Conflict(new { message = "Bạn đã có khoản thanh toán đang chờ xác nhận." });
        if (live is not null)
        {
            if (dto.Method != "VNPay" || live.VnPayExpiresAt is null)
                return Conflict(new { message = "Đang có giao dịch VNPay chưa hết hạn. Vui lòng chờ hoặc tiếp tục thanh toán." });
            return Ok(new { paymentId = live.Id, paymentUrl = PaymentUrl(live, booking.Id, tmn, secret, baseUrl, returnUrl), expiresAt = live.VnPayExpiresAt });
        }

        var paid = await PaidAsync(booking.Id);
        var remaining = booking.AmountDue - paid;
        if (remaining <= 0) return BadRequest(new { message = "Đơn đã thanh toán đủ." });
        var deposit = Booking.CalculateDeposit(booking.TotalAmount);
        var amount = booking.DepositAmount.HasValue || dto.PayFull || paid > 0 || deposit <= 0 ? remaining : deposit;

        var contract = await _db.Contracts.FirstOrDefaultAsync(x => x.BookingId == booking.Id);
        var payment = new Payment
        {
            BookingId = booking.Id, ContractId = contract?.Id, Amount = amount, Method = dto.Method
        };
        payment.TransactionCode = payment.Id.ToString("N");
        if (dto.Method == "VNPay")
        {
            if (decimal.Truncate(amount) != amount || amount <= 0 || amount > 999999999m)
                return BadRequest(new { message = "Số tiền VNPay không hợp lệ." });
            payment.VnPayCreatedDate = vnNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
            payment.VnPayExpiresAt = now.AddMinutes(2);
        }
        _db.Payments.Add(payment);
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        if (dto.Method != "VNPay") return Ok(new { paymentId = payment.Id, paymentUrl = (string?)null });
        return Ok(new { paymentId = payment.Id, paymentUrl = PaymentUrl(payment, booking.Id, tmn, secret, baseUrl, returnUrl), expiresAt = payment.VnPayExpiresAt });
        }
        catch (Exception ex) when (BookingSchedule.IsSerializationFailure(ex))
        {
            return Conflict(new { message = "Giao dịch vừa thay đổi. Hãy tải lại và thử tiếp." });
        }
    }

    private string PaymentUrl(Payment payment, Guid bookingId, string tmn, string secret, string baseUrl, string returnUrl)
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
        if (ip.Contains(':')) ip = "127.0.0.1";

        var p = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["vnp_Version"] = "2.1.0",
            ["vnp_Command"] = "pay",
            ["vnp_TmnCode"] = tmn,
            ["vnp_Amount"] = ((long)(payment.Amount * 100)).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["vnp_CreateDate"] = payment.VnPayCreatedDate!,
            ["vnp_ExpireDate"] = payment.VnPayExpiresAt!.Value.AddHours(7).ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture),
            ["vnp_CurrCode"] = "VND",
            ["vnp_IpAddr"] = ip,
            ["vnp_Locale"] = "vn",
            ["vnp_OrderInfo"] = $"Thanh toan don thue {bookingId:N}",
            ["vnp_OrderType"] = "other",
            ["vnp_ReturnUrl"] = returnUrl,
            ["vnp_TxnRef"] = payment.TransactionCode
        };
        var query = BuildQuery(p);
        var url = $"{baseUrl}?{query}&vnp_SecureHash={HmacSha512(secret, query)}";
        return url;
    }

    // GET /payments/vnpay/return - browser navigation only; IPN verifies and records the payment.
    [HttpGet("vnpay/return")]
    [AllowAnonymous]
    public IActionResult VnPayReturn()
    {
        // A browser return is not the source of truth for payment status.
        var front = _cfg["VNPay:FrontendReturnUrl"];
        if (!string.IsNullOrEmpty(front)) return Redirect(front);
        return Ok(new { message = "Đang chờ thông báo IPN từ VNPay. Kiểm tra lịch sử thanh toán." });
    }

    // GET /payments/vnpay/ipn  (VNPay gọi server-to-server)
    [HttpGet("vnpay/ipn")]
    [AllowAnonymous]
    public async Task<IActionResult> VnPayIpn()
    {
        var r = await Process();
        return Ok(new { RspCode = r.Code, Message = r.Message });
    }

    private async Task<(string Code, string Message)> Process()
    {
        var secret = _cfg["VNPay:HashSecret"];
        if (string.IsNullOrEmpty(secret)) return ("99", "Chưa cấu hình VNPay");

        var p = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in Request.Query)
            if (kv.Key.StartsWith("vnp_") && kv.Key != "vnp_SecureHash" && kv.Key != "vnp_SecureHashType")
                p[kv.Key] = kv.Value.ToString();

        var receivedHash = Request.Query["vnp_SecureHash"].ToString();
        if (receivedHash.Length != 128 || !receivedHash.All(Uri.IsHexDigit) ||
            !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(HmacSha512(secret, BuildQuery(p))), Convert.FromHexString(receivedHash)))
            return ("97", "Invalid signature");

        if (p.GetValueOrDefault("vnp_TmnCode") != _cfg["VNPay:TmnCode"]) return ("97", "Invalid merchant");
        await using var tx = await _db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        try
        {
        var txnRef = p.GetValueOrDefault("vnp_TxnRef", "");
        var payment = await _db.Payments.FirstOrDefaultAsync(x => x.TransactionCode == txnRef);
        if (payment == null || payment.Method != "VNPay") return ("01", "Order not found");

        long.TryParse(p.GetValueOrDefault("vnp_Amount", "0"), out var vnpAmount);
        if (vnpAmount != (long)(payment.Amount * 100)) return ("04", "Invalid amount");
        if (payment.Status is not ("Pending" or "Expired")) return ("02", "Order already confirmed");

        var ok = p.GetValueOrDefault("vnp_ResponseCode") == "00" &&
                 p.GetValueOrDefault("vnp_TransactionStatus") == "00";
        // A delayed signed success must not be discarded: funds may already be received.
        // Admin confirmation still enforces the booking total. Expiry is a checkout deadline, not proof of no funds.
        var transactionNo = p.GetValueOrDefault("vnp_TransactionNo");
        if (ok && !(transactionNo is { Length: > 0 and <= 15 } && transactionNo.All(char.IsAsciiDigit)))
            return ("99", "Invalid transaction number");
        if (!ok && payment.Status == "Expired") return ("02", "Order already confirmed");
        payment.Status = ok ? "Verified" : p.GetValueOrDefault("vnp_ResponseCode") == "11" ? "Expired" : "Failed";
        if (ok)
        {
            payment.PaidAt = DateTime.UtcNow;
            payment.VnPayTransactionNo = transactionNo;
        }
        var customerId = await _db.Bookings.Where(b => b.Id == payment.BookingId).Select(b => b.CustomerId).FirstOrDefaultAsync();
        if (customerId != Guid.Empty)
            _publisher.Add(customerId, "payment", ok ? "VNPay đã nhận tiền" : "Thanh toán thất bại",
                $"Giao dịch {payment.Id}: " + (ok ? "đang chờ quản trị viên xác nhận." : "không thành công, vui lòng thử lại."));
        if (ok) foreach (var adminId in await _publisher.AdminIdsAsync())
            _publisher.Add(adminId, "payment", "VNPay chờ xác nhận", $"Giao dịch {payment.Id} cần đối soát.");
        await _db.SaveChangesAsync();

        await tx.CommitAsync();
        return ("00", ok ? "Confirm Success" : "Payment failed");
        }
        catch (Exception ex) when (BookingSchedule.IsSerializationFailure(ex))
        {
            return ("99", "Concurrent update; retry IPN");
        }
    }

    private Guid? GetCurrentUserId()
    {
        var userId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(userId, out var customerId) ? customerId : null;
    }

    private async Task<decimal> PaidAsync(Guid bookingId) =>
        await _db.Payments.Where(x => x.BookingId == bookingId && x.Status == "Success")
            .SumAsync(x => (decimal?)x.Amount) ?? 0m;

    private static string BuildQuery(SortedDictionary<string, string> p) =>
        string.Join("&", p.Where(kv => !string.IsNullOrEmpty(kv.Value))
            .Select(kv => $"{WebUtility.UrlEncode(kv.Key)}={WebUtility.UrlEncode(kv.Value)}"));

    private static string HmacSha512(string key, string data)
    {
        using var h = new HMACSHA512(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(h.ComputeHash(Encoding.UTF8.GetBytes(data))).ToLower();
    }
}
