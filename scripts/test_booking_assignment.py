"""Opt-in smoke test against a disposable RENTO database, no external dependencies.

Requires a NEW Pending booking made by the customer, with license and no payments.
This test confirms the order, creates a support ticket and records a cash payment.
Never point it at real customer data.
"""
import argparse
import concurrent.futures
import json
import os
import threading
import urllib.error
import urllib.request

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--apply-to-test-db", action="store_true", required=True)
parser.add_argument("--base-url", default="http://localhost:5110")
parser.add_argument("--booking-id", required=True)
args = parser.parse_args()
base = args.base_url.rstrip("/")
booking_id = args.booking_id.lower()
tokens = {
    name: os.environ["RENTO_" + name.upper() + "_TOKEN"]
    for name in ("customer", "staff_a", "staff_b", "admin")
}


def call(role, method, path, body=None, expected=(200,)):
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(
        base + "/" + path, data=data, method=method,
        headers={"Authorization": "Bearer " + tokens[role], "Content-Type": "application/json"},
    )
    try:
        with urllib.request.urlopen(req, timeout=30) as res:
            status, payload = res.status, res.read()
    except urllib.error.HTTPError as exc:
        status, payload = exc.code, exc.read()
    assert status in expected, f"{role} {method} {path}: {status}, expected {expected}"
    try:
        value = json.loads(payload)
    except (ValueError, UnicodeDecodeError):
        value = None
    return status, value


def booking_row(role, path="bookings"):
    _, rows = call(role, "GET", path)
    return next((row for row in rows if row["id"].lower() == booking_id), None)


assert booking_row("customer", "bookings/my")["status"] == "Pending"
for staff in ("staff_a", "staff_b"):
    assert booking_row(staff)["assignedStaffId"] is None

_, ticket = call("customer", "POST", "support-requests", {
    "title": "Booking assignment test", "category": "Đặt xe",
    "content": "Disposable authorization test", "bookingId": booking_id,
}, (201,))
ticket_id = ticket["id"]
for staff in ("staff_a", "staff_b"):
    call(staff, "GET", "support-requests/" + ticket_id, expected=(404,))

barrier = threading.Barrier(2)


def confirm(staff):
    barrier.wait()
    code, _ = call(staff, "POST", f"bookings/{booking_id}/confirm", expected=(200, 409))
    return staff, code


with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
    results = dict(pool.map(confirm, ("staff_a", "staff_b")))
assert sorted(results.values()) == [200, 409], results
winner = next(role for role, code in results.items() if code == 200)
loser = next(role for role, code in results.items() if code == 409)
owned = booking_row(winner)
assert owned["status"] == "Confirmed" and owned["assignedStaffId"]
assert booking_row(loser) is None
assert booking_row("admin")["assignedStaffId"] == owned["assignedStaffId"]
assert booking_row("customer", "bookings/my")["assignedStaffId"] == owned["assignedStaffId"]

# API authorization, not just UI visibility.
call(loser, "PATCH", f"bookings/{booking_id}/status", {"status": "Cancelled"}, (409,))
call(loser, "GET", f"bookings/{booking_id}/driving-license", expected=(403,))
call(winner, "GET", f"bookings/{booking_id}/driving-license", expected=(200,))
call(loser, "GET", f"bookings/{booking_id}/handovers", expected=(404,))
call(loser, "POST", "contracts", {"bookingId": booking_id}, (403,))
call(loser, "POST", f"contracts/documents/{booking_id}/export", expected=(403,))
call(loser, "GET", f"contracts/documents/{booking_id}/signed", expected=(403,))
call(loser, "GET", f"rental-extensions/booking/{booking_id}", expected=(403,))
call(loser, "POST", f"bookings/{booking_id}/return", {
    "mileage": 0, "carStatus": "Available", "lateFee": 0, "damageFee": 0,
}, (403,))

_, detail = call(winner, "GET", "support-requests/" + ticket_id)
assert detail["bookingId"] == booking_id and detail["staffId"] == owned["assignedStaffId"]
for method, suffix, body in (
    ("GET", "", None), ("GET", "/attachment", None), ("GET", "/customer-avatar", None),
    ("PATCH", "/status", {"status": "Closed"}),
    ("PATCH", "/assign", {"staffId": None}),
    ("POST", "/replies", {"content": "Unauthorized attempt", "isInternal": False}),
):
    call(loser, method, "support-requests/" + ticket_id + suffix, body, (403, 404))
call(winner, "PATCH", "support-requests/" + ticket_id + "/assign", {"staffId": None}, (409,))
call(winner, "POST", "support-requests/" + ticket_id + "/replies", {
    "content": "Authorized response", "isInternal": False,
})
call(winner, "PATCH", "support-requests/" + ticket_id + "/status", {"status": "Closed"}, (204,))

_, payment = call("customer", "POST", "payments", {
    "bookingId": booking_id, "method": "Cash", "payFull": True,
})
payment_id = payment["paymentId"]
_, losing_payments = call(loser, "GET", "payments")
assert not any(p["id"] == payment_id for p in losing_payments)
call(loser, "PATCH", f"payments/{payment_id}/confirm", expected=(403,))
call("admin", "PATCH", f"payments/{payment_id}/confirm", expected=(403,))
call(winner, "PATCH", f"payments/{payment_id}/confirm")

print("PASS: one owner, protected booking, support, license, payment and contract endpoints.")
