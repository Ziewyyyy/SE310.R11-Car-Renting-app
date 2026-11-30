namespace CarRentalAPI.Models;

public class SupportReply
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid SupportRequestId { get; set; }

    // Id của người gửi (User). Là nhân viên nếu IsFromCustomer = false, là khách nếu = true.
    // Giữ tên StaffId để không phải đổi migration/code admin đã có.
    public Guid StaffId { get; set; }

    public string Content { get; set; } = "";

    // true = ghi chú nội bộ (khách hàng không nhìn thấy)
    public bool IsInternal { get; set; }

    // true = tin nhắn do khách hàng gửi trong ticket
    public bool IsFromCustomer { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // Navigation property
    public SupportRequest? SupportRequest { get; set; }
}
