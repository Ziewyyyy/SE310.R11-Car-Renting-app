"""Static regression guard; real build, PostgreSQL and VNPay sandbox tests remain required."""
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
def read(path):
    return (ROOT / path).read_text(encoding="utf-8-sig")

booking = read("CarRentalAPI/Controllers/BookingsController.cs")
pickup = read("CarRentalAPI/Controllers/BookingsController.Handover.cs")
contract = read("CarRentalAPI/Controllers/ContractsController.cs")
payments = read("CarRentalAPI/Controllers/PaymentsController.cs")
refund = read("CarRentalAPI/Controllers/PaymentsController.VnPayRefund.cs")
worker = read("CarRentalAPI/Services/VnPayAutoRefund.cs")
program = read("CarRentalAPI/Program.cs")
gateway = read("CarRentalAPI/Services/VnPayRefundGateway.cs")
profile = read("CarRentalFE/Components/Pages/user/Profile.razor")
contracts_view = read("CarRentalFE/Components/Operations/ContractsView.razor")
rentals = read("CarRentalFE/Components/Operations/RentalsView.razor")
api = read("CarRentalFE/Services/CarApiService.cs")
migration = read("CarRentalAPI/Migrations/20261224103000_ReturnAppointmentAndVnPayExpiry.cs")
snapshot = read("CarRentalAPI/Migrations/AppDbContextModelSnapshot.cs")

checks = {
    "pickup staff only": '[Authorize(Roles = UserRoles.Staff)]\n    [HttpPost("{id:guid}/pickup-inspection")]' in pickup,
    "pickup before contract": 'booking.Status == "Confirmed" && !hasContract' in pickup,
    "pickup requires full confirmed payment": 'p.Status == "Success"' in pickup and 'paid < booking.AmountDue' in pickup,
    "pickup requires photo": "photos.Count == 0" in pickup,
    "no duplicate pickup": 'r.RecordType == "Pickup" || r.RecordType == "Return"' in pickup,
    "contract staff only": '[Authorize(Roles = UserRoles.Staff)]\n    [HttpPost]' in contract,
    "contract requires pickup before creation": contract.index('r.RecordType == "Pickup"') < contract.index("var contract = new Contract"),
    "contract requires confirmed payment": 'paid < required' in contract,
    "pickup list frontend": "PickupCandidates" in contracts_view and "b.HasPaidInFull" in contracts_view,
    "rental delivery frontend guard": "rental.HasPickupRecord" in rentals,
    "return customer only": '[Authorize(Roles = UserRoles.Customer)]\n    [HttpPost("{id:guid}/return-request")]' in booking,
    "return ownership": "b.Id == id && b.CustomerId == userId.Value" in booking,
    "return future": "appointment <= DateTime.UtcNow" in booking,
    "return weekdays": "DayOfWeek.Saturday or DayOfWeek.Sunday" in booking,
    "return hours local": "TimeSpan.FromHours(8)" in booking and "TimeSpan.FromHours(17)" in booking and "appointment.AddHours(7)" in booking,
    "return appointment persists": "booking.ReturnAppointmentAt = appointment" in booking,
    "return requested mandatory": 'booking.Status != "ReturnRequested"' in booking,
    "return frontend requires appointment": "returnDay.HasValue" in profile and "RequestReturnCarAsync(SelectedBooking.BookingId, appointment)" in profile,
    "return api payload": "new { appointmentAt }" in api,
    "return staff appointment displayed": "ReturnAppointmentAt" in contracts_view,
    "VNPay and cash only": 'dto.Method is not ("VNPay" or "Cash")' in payments and '("MoMo",' not in profile,
    "expiry 2 minutes": "payment.VnPayExpiresAt = now.AddMinutes(2)" in payments,
    "expiry sent to gateway": '["vnp_ExpireDate"] = payment.VnPayExpiresAt' in payments,
    "reuse active transaction": "PaymentUrl(live" in payments,
    "serializable new payment": "BeginTransactionAsync(System.Data.IsolationLevel.Serializable)" in payments,
    "browser cannot record payment": "Process()" not in payments.split("public IActionResult VnPayReturn()")[1].split('public async Task<IActionResult> VnPayIpn()')[0],
    "IPN verifies hash and merchant": "FixedTimeEquals" in payments and 'p.GetValueOrDefault("vnp_TmnCode") != _cfg["VNPay:TmnCode"]' in payments,
    "IPN amount validation": "vnpAmount != (long)(payment.Amount * 100)" in payments,
    "late success preserved": 'payment.Status is not ("Pending" or "Expired")' in payments,
    "admin confirmation": 'p.Method == "Cash" ? !User.IsInRole(UserRoles.Staff) : !User.IsInRole(UserRoles.Admin)' in payments,
    "refund queue inside return transaction": booking.index("VnPayAutoRefund.QueueAsync") < booking.index("booking.Status = \"Completed\""),
    "refund deposit less fees": "(booking.DepositAmount ?? 0m) - dto.LateFee - dto.DamageFee" in booking,
    "refund capped per payment": "payment.Amount - prior" in worker,
    "only confirmed VNPay queued": 'p.Status == "Success" && p.Method == "VNPay"' in worker,
    "durable claim": 'r.Status == "QueuedGateway"' in worker and 'SetProperty(r => r.Status, "PendingGateway")' in worker,
    "claim before sending": worker.index("var claimed =") < worker.index("gateway.SendAsync"),
    "only verified gateway success recorded": worker.index("gateway.SendAsync") < worker.index('SetProperty(r => r.Status, "Success")'),
    "gateway signature verified": "CryptographicOperations.FixedTimeEquals" in gateway,
    "manual refund respects queue": 'r.Status == "QueuedGateway"' in payments and 'r.Status == "QueuedGateway"' in refund,
    "overpayment visible": "CanRefundOverpayment" in payments,
    "worker registered": "AddHostedService<VnPayAutoRefundWorker>" in program,
    "migration appointment": '"ReturnAppointmentAt"' in migration and '"ReturnAppointmentAt"' in snapshot,
    "migration expiry": '"VnPayExpiresAt"' in migration and '"VnPayExpiresAt"' in snapshot,
}
failed = [name for name, passed in checks.items() if not passed]
if failed:
    raise SystemExit("FAIL: " + ", ".join(failed))
print(f"PASS: {len(checks)} static workflow regression guards (not runtime tests).")
