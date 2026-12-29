using System.Net;
using System.Net.Http.Json;
using CarRentalFE.Models;

namespace CarRentalFE.Services;

public class CarApiService
{
    private readonly HttpClient _http;
    private readonly AuthService _auth;
    public CarApiService(HttpClient http, AuthService auth) { _http = http; _auth = auth; }

    public async Task<(bool Ok, string? Error, BookingCreated? Booking)> CreateBookingAsync(BookingCreateRequest r, Stream licenseStream, string licenseName)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(r.CarId.ToString()), "CarId");
        form.Add(new StringContent(r.PickupDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)), "PickupDate");
        form.Add(new StringContent(r.ReturnDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)), "ReturnDate");
        form.Add(new StringContent(r.PickupTime), "PickupTime");
        using var file = new StreamContent(licenseStream);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "license", licenseName);
        using var res = await client.PostAsync("bookings", form);
        if (res.IsSuccessStatusCode) return (true, null, await res.Content.ReadFromJsonAsync<BookingCreated>());
        return (false, await ReadErrorAsync(res), null);
    }

    public async Task<List<MyBookingItem>> GetMyBookingsAsync(Guid? unused = null)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        return await client.GetFromJsonAsync<List<MyBookingItem>>("bookings/my") ?? new();
    }

    public async Task<List<AdminBookingItem>> GetAdminBookingsAsync(string? status = null)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        var url = "bookings" + (string.IsNullOrWhiteSpace(status) ? "" : "?status=" + Uri.EscapeDataString(status));
        return await client.GetFromJsonAsync<List<AdminBookingItem>>(url) ?? new();
    }

    public async Task<(bool Ok, string? Error)> UpdateBookingStatusAsync(Guid id, string status)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        using var response = await client.PatchAsJsonAsync($"bookings/{id}/status", new { status });
        return response.IsSuccessStatusCode ? (true, null) : (false, await ReadErrorAsync(response));
    }

    public Task<(bool Ok, string? Error)> ConfirmBookingAsync(Guid bookingId) =>
        AuthSendAsync(HttpMethod.Post, $"bookings/{bookingId}/confirm", null);
    public async Task<List<AssigneeItem>> GetBookingAssignmentStaffAsync()
    {
        var client = await _auth.GetAuthorizedClientAsync();
        return await client.GetFromJsonAsync<List<AssigneeItem>>("bookings/assignment-staff") ?? new();
    }
    public Task<(bool Ok, string? Error)> AssignBookingStaffAsync(Guid bookingId, Guid staffId) =>
        AuthSendAsync(HttpMethod.Patch, $"bookings/{bookingId}/assign-staff", new { staffId });

    public Task<(bool Ok, string? Error)> CompleteReturnAsync(Guid bookingId) =>
        AuthSendAsync(HttpMethod.Post, $"bookings/{bookingId}/complete-return", null);
    public Task<(bool Ok, string? Error)> CreateContractAsync(Guid bookingId) =>
        AuthSendAsync(HttpMethod.Post, "contracts", new { bookingId });
    public Task<(bool Ok, string? Error)> ConfirmPaymentAsync(Guid id) =>
        AuthSendAsync(HttpMethod.Patch, $"payments/{id}/confirm", null);

    public Task<(bool Ok, string? Error)> RequestReturnCarAsync(Guid bookingId, DateTimeOffset appointmentAt) =>
        AuthSendAsync(HttpMethod.Post, $"bookings/{bookingId}/return-request", new { appointmentAt });

    public async Task<List<RentalExtensionItem>> GetMyRentalExtensionsAsync(Guid bookingId)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        return await client.GetFromJsonAsync<List<RentalExtensionItem>>($"rental-extensions/booking/{bookingId}") ?? new();
    }

    public async Task<(bool Ok, string? Error)> RequestRentalExtensionAsync(Guid bookingId, DateTime newReturnDate)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        using var response = await client.PostAsJsonAsync("rental-extensions", new { bookingId, newReturnDate });
        return response.IsSuccessStatusCode ? (true, null) : (false, await ReadErrorAsync(response));
    }

    public Task<(bool Ok, string? Error)> RecordRefundAsync(Guid id, decimal amount, string reference, string reason) =>
        AuthSendAsync(HttpMethod.Post, $"payments/{id}/refunds", new { amount, reference, reason });

    public async Task<List<PaymentInfo>> GetPaymentsAsync(bool mine)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        return await client.GetFromJsonAsync<List<PaymentInfo>>(mine ? "payments/my" : "payments") ?? new();
    }

    public async Task<(bool Ok, string? Error, string? Url)> CreatePaymentAsync(Guid bookingId, string method, bool payFull, DateTimeOffset? pickupAppointmentAt = null)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        using var res = await client.PostAsJsonAsync("payments", new { bookingId, method, payFull, pickupAppointmentAt });
        if (!res.IsSuccessStatusCode) return (false, await ReadErrorAsync(res), null);
        return (true, null, (await res.Content.ReadFromJsonAsync<PaymentCreated>())?.PaymentUrl);
    }

    private async Task<(bool Ok, string? Error)> AuthSendAsync(HttpMethod method, string url, object? body)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        using var req = new HttpRequestMessage(method, url);
        if (body != null) req.Content = JsonContent.Create(body);
        using var res = await client.SendAsync(req);
        return res.IsSuccessStatusCode ? (true, null) : (false, await ReadErrorAsync(res));
    }

    public async Task<(byte[]? Bytes, string? Name, string? MediaType, string? Error)> GetDrivingLicenseAsync(Guid bookingId)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        using var res = await client.GetAsync($"bookings/{bookingId}/driving-license");
        if (!res.IsSuccessStatusCode)
            return (null, null, null, await ReadErrorAsync(res));

        return (await res.Content.ReadAsByteArrayAsync(),
            res.Content.Headers.ContentDisposition?.FileNameStar ?? res.Content.Headers.ContentDisposition?.FileName?.Trim('"'),
            res.Content.Headers.ContentType?.MediaType, null);
    }

    public async Task<(byte[]? Bytes, string? Name, string? MediaType, string? Error)> DownloadContractDocumentAsync(Guid bookingId, string kind)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        var url = $"contracts/documents/{bookingId}/{kind}";
        using var res = kind == "export" ? await client.PostAsync(url, null) : await client.GetAsync(url);
        if (!res.IsSuccessStatusCode) return (null, null, null, await ReadErrorAsync(res));
        return (await res.Content.ReadAsByteArrayAsync(),
            res.Content.Headers.ContentDisposition?.FileNameStar ?? res.Content.Headers.ContentDisposition?.FileName?.Trim('"'),
            res.Content.Headers.ContentType?.MediaType, null);
    }

    public async Task<(bool Ok, string? Error)> UploadSignedContractAsync(Guid bookingId, Stream stream, bool confirmedSigned)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        using var form = new MultipartFormDataContent();
        using var file = new StreamContent(stream);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", "signed.pdf");
        form.Add(new StringContent(confirmedSigned ? "true" : "false"), "confirmedSigned");
        using var res = await client.PostAsync($"contracts/documents/{bookingId}/signed", form);
        return res.IsSuccessStatusCode ? (true, null) : (false, await ReadErrorAsync(res));
    }

    public async Task<List<ContractListItem>> GetContractsAsync(string? status = null)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        var url = "contracts" + (string.IsNullOrWhiteSpace(status) ? "" : "?status=" + Uri.EscapeDataString(status));
        return await client.GetFromJsonAsync<List<ContractListItem>>(url) ?? new();
    }

    public async Task<List<ContractListItem>> GetMyContractsAsync()
    {
        var client = await _auth.GetAuthorizedClientAsync();
        return await client.GetFromJsonAsync<List<ContractListItem>>("contracts/my") ?? new();
    }

    public async Task<PagedResult<CarListItem>> GetCarsAsync(CarQuery q)
    {
        var p = new List<string>();
        void Add(string k, object? v) { if (v != null && v.ToString() != "") p.Add($"{k}={Uri.EscapeDataString(v.ToString()!)}"); }
        Add("purpose", q.Purpose); Add("keyword", q.Keyword); Add("brandId", q.BrandId); Add("categoryId", q.CategoryId);
        Add("minPrice", q.MinPrice); Add("maxPrice", q.MaxPrice); Add("seats", q.Seats);
        Add("status", q.Status); Add("sort", q.Sort);
        Add("pickupDate", q.PickupDate?.ToString("yyyy-MM-dd")); Add("pickupTime", q.PickupTime); Add("returnDate", q.ReturnDate?.ToString("yyyy-MM-dd")); Add("page", q.Page); Add("pageSize", q.PageSize);
        var url = "cars" + (p.Count > 0 ? "?" + string.Join("&", p) : "");
        return await _http.GetFromJsonAsync<PagedResult<CarListItem>>(url) ?? new PagedResult<CarListItem>();
    }

    public async Task<CarDetailResponse?> GetCarAsync(Guid id)
    {
        var res = await _http.GetAsync($"cars/{id}");
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<CarDetailResponse>();
    }

    public async Task<(bool Ok, string? Error, Guid? Id)> CreateCarAsync(CarSaveRequest r)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        using var res = await client.PostAsJsonAsync("cars", r);
        if (res.IsSuccessStatusCode) return (true, null, (await res.Content.ReadFromJsonAsync<CreatedResult>())?.Id);
        return (false, await ReadErrorAsync(res), null);
    }
    public Task<(bool Ok, string? Error)> UpdateCarAsync(Guid id, CarSaveRequest r) => AuthSendAsync(HttpMethod.Put, $"cars/{id}", r);
    public Task<(bool Ok, string? Error)> SetCarStatusAsync(Guid id, string status) => AuthSendAsync(HttpMethod.Patch, $"cars/{id}/status", new { status });
    public Task<(bool Ok, string? Error)> DeleteCarAsync(Guid id) => AuthSendAsync(HttpMethod.Delete, $"cars/{id}", null);
    public Task<(bool Ok, string? Error)> AddCarImageAsync(Guid id, string url, bool isPrimary) => AuthSendAsync(HttpMethod.Post, $"cars/{id}/images", new { url, isPrimary });
    public async Task<List<BrandItem>> GetBrandsAsync() => await _http.GetFromJsonAsync<List<BrandItem>>("car-brands") ?? new();
    public async Task<List<CategoryItem>> GetCategoriesAsync() => await _http.GetFromJsonAsync<List<CategoryItem>>("car-categories") ?? new();
    public Task<(bool Ok, string? Error)> SaveBrandAsync(Guid? id, BrandSaveRequest r) => id == null ? AuthSendAsync(HttpMethod.Post, "car-brands", r) : AuthSendAsync(HttpMethod.Put, $"car-brands/{id}", r);
    public Task<(bool Ok, string? Error)> SaveCategoryAsync(Guid? id, CategorySaveRequest r) => id == null ? AuthSendAsync(HttpMethod.Post, "car-categories", r) : AuthSendAsync(HttpMethod.Put, $"car-categories/{id}", r);
    public async Task<DashboardSummary?> GetDashboardAsync() => await (await _auth.GetAuthorizedClientAsync()).GetFromJsonAsync<DashboardSummary>("admin/dashboard");

    private static async Task<string> ReadErrorAsync(HttpResponseMessage res)
    {
        try { var err = await res.Content.ReadFromJsonAsync<ApiError>(); if (!string.IsNullOrWhiteSpace(err?.Message)) return err.Message; }
        catch { }
        return $"Lỗi {(int)res.StatusCode}: {res.ReasonPhrase}";
    }
    public async Task<List<AdminCustomerInfo>> GetAdminCustomersAsync()
    {
        var client = await _auth.GetAuthorizedClientAsync();
        return await client.GetFromJsonAsync<List<AdminCustomerInfo>>("admin/customers") ?? new();
    }

    public async Task<List<AdminCustomerBooking>> GetAdminCustomerBookingsAsync(Guid customerId)
    {
        var client = await _auth.GetAuthorizedClientAsync();
        return await client.GetFromJsonAsync<List<AdminCustomerBooking>>($"admin/customers/{customerId}/bookings") ?? new();
    }

    private class ApiError { public string? Message { get; set; } }
    private class CreatedResult { public Guid Id { get; set; } }
}

public record BookingCreateRequest(Guid CarId, DateTime PickupDate, DateTime ReturnDate, string PickupTime = "09:00");
public record BookingCreated(Guid Id, decimal TotalAmount, string Status, DateTime? PendingExpiresAt = null);
public record MyBookingItem(Guid Id, DateTime PickupDate, DateTime ReturnDate, decimal TotalAmount, string Status, DateTime CreatedAt, Guid CarId, string CarName, string? LicensePlate, string? PrimaryImage, decimal? DepositAmount = null, decimal? AmountDue = null, int? PickupMileage = null, int? ReturnMileage = null, DateTime? ReturnAppointmentAt = null, int CarMileage = 0, DateTime? PickupAppointmentAt = null, Guid? AssignedStaffId = null, string? AssignedStaffName = null, decimal ApprovedExtensionAmount = 0, decimal? ReturnFees = null, decimal? SettlementRefundAmount = null, decimal PaidAmount = 0, bool HasPendingPayment = false, DateTime? PendingExpiresAt = null);
public record AdminBookingItem(
    Guid Id,
    DateTime PickupDate,
    DateTime ReturnDate,
    decimal TotalAmount,
    string Status,
    DateTime CreatedAt,
    Guid CustomerId,
    string CustomerName,
    string? Phone,
    string? Email,
    Guid CarId,
    string CarName,
    string PlateNumber,
    decimal? AmountDue = null,
    string? PrimaryImage = null,
    bool HasPickupRecord = false,
    bool HasReturnRecord = false,
    bool HasPaidInFull = false,
    DateTime? ReturnAppointmentAt = null,
    int CarMileage = 0,
    bool HasContractDraft = false,
    bool HasSignedContract = false,
    DateTime? PickupAppointmentAt = null,
    bool HasDrivingLicense = false,
    Guid? AssignedStaffId = null,
    string? AssignedStaffName = null,
    bool CanAssignStaff = false,
    decimal ApprovedExtensionAmount = 0,
    decimal? ReturnFees = null,
    decimal? SettlementRefundAmount = null,
    decimal PaidAmount = 0,
    bool HasPendingPayment = false
);
public record PaymentInfo(Guid Id, Guid BookingId, decimal Amount, string Method, string Status, DateTime? PaidAt = null, string? TransactionCode = null, string? CustomerName = null, Guid? ContractId = null,
    decimal RefundedAmount = 0, string? BookingStatus = null, bool CanRefundViaVnPay = false,
    Guid? PendingGatewayRefundId = null, decimal? PendingGatewayRefundAmount = null, string? PendingGatewayRefundReference = null, DateTime? VnPayExpiresAt = null, bool QueuedGatewayRefund = false, bool CanRefundOverpayment = false);
public record PaymentCreated(Guid PaymentId, string? PaymentUrl);
public record ContractListItem(Guid Id, Guid BookingId, DateTime SignedAt, DateTime StartDate, DateTime EndDate, decimal DepositAmount, string Status, string CustomerName, string CarName, decimal TotalAmount, bool HasSignedDocument = false);

public record AdminCustomerInfo(Guid Id, string Name, string Email, string Phone, string? Address,
    bool IsDisabled, int OrderCount, decimal TotalSpent, DateTime? LastOrderDate);
public record AdminCustomerBooking(Guid Id, DateTime CreatedAt, DateTime PickupDate, DateTime ReturnDate,
    decimal TotalAmount, string Status, string CarName, string? LicensePlate);


