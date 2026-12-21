using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CarRentalAPI.Models;

namespace CarRentalAPI.Services;

public sealed class VnPayRefundGateway(HttpClient http, IConfiguration configuration, IWebHostEnvironment environment)
{
    private static readonly string[] RequestFields =
    [
        "vnp_RequestId", "vnp_Version", "vnp_Command", "vnp_TmnCode", "vnp_TransactionType", "vnp_TxnRef",
        "vnp_Amount", "vnp_TransactionNo", "vnp_TransactionDate", "vnp_CreateBy", "vnp_CreateDate", "vnp_IpAddr", "vnp_OrderInfo"
    ];

    private static readonly string[] ResponseFields =
    [
        "vnp_ResponseId", "vnp_Command", "vnp_ResponseCode", "vnp_Message", "vnp_TmnCode",
        "vnp_TxnRef", "vnp_Amount", "vnp_BankCode", "vnp_PayDate", "vnp_TransactionNo",
        "vnp_TransactionType", "vnp_TransactionStatus", "vnp_OrderInfo"
    ];

    public bool IsConfigured => TryGetEndpoint(out _) &&
        !string.IsNullOrWhiteSpace(configuration["VNPay:TmnCode"]) &&
        !string.IsNullOrWhiteSpace(configuration["VNPay:HashSecret"]) &&
        IPAddress.TryParse(configuration["VNPay:RefundServerIp"], out _);

    private bool TryGetEndpoint(out Uri? uri) =>
        Uri.TryCreate(configuration["VNPay:RefundUrl"], UriKind.Absolute, out uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || (uri.IsLoopback && environment.IsDevelopment() && uri.Scheme == Uri.UriSchemeHttp));

    // A false result may mean VNPay processed the request but its final response was not received.
    public async Task<bool> SendAsync(Payment payment, Refund refund, Guid actor)
    {
        if (!TryGetEndpoint(out var endpoint)) return false;
        var merchant = configuration["VNPay:TmnCode"] ?? "";
        var secret = configuration["VNPay:HashSecret"] ?? "";
        var amount = decimal.ToInt64(refund.Amount * 100).ToString(CultureInfo.InvariantCulture);
        var transactionType = refund.Amount == payment.Amount ? "02" : "03";
        var orderInfo = "Refund " + refund.Reference;
        var payload = new Dictionary<string, string>
        {
            ["vnp_RequestId"] = refund.Reference!,
            ["vnp_Version"] = "2.1.0",
            ["vnp_Command"] = "refund",
            ["vnp_TmnCode"] = merchant,
            ["vnp_TransactionType"] = transactionType,
            ["vnp_TxnRef"] = payment.TransactionCode!,
            ["vnp_Amount"] = amount,
            ["vnp_TransactionNo"] = payment.VnPayTransactionNo ?? "",
            ["vnp_TransactionDate"] = payment.VnPayCreatedDate!,
            ["vnp_CreateBy"] = actor.ToString("N"),
            ["vnp_CreateDate"] = DateTime.UtcNow.AddHours(7).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture),
            ["vnp_IpAddr"] = configuration["VNPay:RefundServerIp"] ?? "",
            ["vnp_OrderInfo"] = orderInfo
        };
        payload["vnp_SecureHash"] = Convert.ToHexString(Sign(secret, string.Join('|', RequestFields.Select(field => payload[field])))).ToLowerInvariant();

        try
        {
            var requestBody = payload.ToDictionary(field => field.Key, field => (object)field.Value);
            requestBody["vnp_Amount"] = decimal.ToInt64(refund.Amount * 100);
            using var body = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(endpoint, body);
            if (!response.IsSuccessStatusCode) return false;
            var result = await response.Content.ReadFromJsonAsync<Dictionary<string, JsonElement>>();
            if (result is null) return false;

            string Read(string name) => result.TryGetValue(name, out var value) ? value.ToString() : "";
            var responseHash = Read("vnp_SecureHash");
            if (responseHash.Length != 128 || !responseHash.All(Uri.IsHexDigit)) return false;
            var signature = Sign(secret, string.Join('|', ResponseFields.Select(Read)));
            return CryptographicOperations.FixedTimeEquals(signature, Convert.FromHexString(responseHash)) &&
                Read("vnp_Command") == "refund" && Read("vnp_TmnCode") == merchant &&
                Read("vnp_TxnRef") == payment.TransactionCode && Read("vnp_OrderInfo") == orderInfo &&
                Read("vnp_Amount") == amount && Read("vnp_TransactionType") == transactionType &&
                Read("vnp_ResponseCode") == "00" && Read("vnp_TransactionStatus") == "00";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return false;
        }
    }

    private static byte[] Sign(string secret, string data) =>
        HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(data));
}
