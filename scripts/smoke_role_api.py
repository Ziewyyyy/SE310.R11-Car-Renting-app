"""Read-only API permission smoke test for a running local RENTO backend.

python scripts/smoke_role_api.py --api http://localhost:5110
Prompts for three disposable test accounts; passwords and tokens are not printed.
Only login and GET endpoints are called. No test records are created or edited.
"""
import argparse
import getpass
import json
import urllib.error
import urllib.request
from urllib.parse import urlsplit

parser = argparse.ArgumentParser()
parser.add_argument("--api", default="http://localhost:5110")
args = parser.parse_args()
if urlsplit(args.api).hostname not in ("localhost", "127.0.0.1", "::1"):
    parser.error("Use a locally running test backend.")
base = args.api.rstrip("/")
def request(path, token=None, body=None):
    headers = {"Accept": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    data = None
    if body is not None:
        data = json.dumps(body).encode("utf-8")
        headers["Content-Type"] = "application/json"
    req = urllib.request.Request(base + "/" + path, data=data, headers=headers)
    try:
        with urllib.request.urlopen(req, timeout=15) as response:
            return response.status, response.read()
    except urllib.error.HTTPError as error:
        return error.code, b""

tokens = {}
for role in ("Admin", "Staff", "Customer"):
    email = input(f"{role} test account email: ").strip()
    password = getpass.getpass(f"{role} password: ")
    status, body = request("auth/login", body={"email": email, "password": password})
    del password
    if status != 200:
        raise SystemExit(f"Login failed for {role}: {status}")
    result = json.loads(body)
    if result["user"]["role"] != role:
        raise SystemExit(f"Wrong account role for {role}")
    tokens[role] = result["accessToken"]
    del result, body

cases = {
    "admin/session": {"Admin"},
    "staff/session": {"Staff"},
    "users/customer-session": {"Customer"},
    "admin/dashboard?days=7": {"Admin", "Staff"},
    "admin/reports/saved": {"Admin", "Staff"},
    "admin/customers": {"Admin"},
    "users?role=Staff": {"Admin"},
    "bookings": {"Admin", "Staff"},
    "contracts": {"Admin", "Staff"},
    "rental-extensions": {"Admin", "Staff"},
    "test-drives": {"Admin", "Staff"},
    "payments": {"Admin", "Staff"},
    "reviews/admin": {"Admin", "Staff"},
    "support-requests": {"Staff"},
    "support-requests/assignees": {"Staff"},
    "notifications": {"Admin", "Customer"},
    "bookings/my": {"Customer"},
    "support-requests/mine": {"Customer"},
}
failures = []
for path, allowed in cases.items():
    for role, token in {**tokens, "Anonymous": None}.items():
        actual, body = request(path, token)
        expected = 200 if role in allowed else (401 if role == "Anonymous" else 403)
        if actual != expected:
            failures.append(f"{role} GET /{path}: expected {expected}, got {actual}")
        elif path in ("admin/session", "staff/session", "users/customer-session") and role in allowed:
            if json.loads(body).get("role") != role:
                failures.append(f"{role} GET /{path}: mismatched role")
if failures:
    print("\n".join(failures))
    raise SystemExit(1)
print(f"PASS: {len(cases) * 4} live read-only permission checks.")
