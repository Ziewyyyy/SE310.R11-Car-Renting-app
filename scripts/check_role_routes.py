"""Offline source checks for RENTO role routes and permission boundaries.

Run from any directory: python scripts/check_role_routes.py
These checks supplement, not replace, builds and end-to-end tests.
"""
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
FE = ROOT / "CarRentalFE/Components"
API = ROOT / "CarRentalAPI/Controllers"
checks = 0

def require(condition, message):
    global checks
    if not condition:
        raise AssertionError(message)
    checks += 1

def read(path):
    return path.read_text(encoding="utf-8-sig")

routes = {}
for file in (FE / "Pages").rglob("*.razor"):
    content = read(file)
    for route in re.findall(r'^@page\s+"([^"]+)"', content, re.M):
        key = route.lower().rstrip("/") or "/"
        require(key not in routes, f"Duplicate route: {route}")
        routes[key] = file
        if route == "/admin" or route.startswith("/admin/"):
            require("@layout AdminLayout" in content and file.parent.name == "admin", str(file))
        elif route == "/staff" or route.startswith("/staff/"):
            require("@layout StaffLayout" in content and file.parent.name == "staff", str(file))
        elif route.startswith("/user/"):
            require("@layout CustomerLayout" in content or "@layout UserLayout" in content, str(file))

common = {"dashboard", "reports", "account-info", "vehicles", "rentals",
          "rental-extensions", "test-drives", "contracts", "payments", "reviews"}
for area, exclusive in (("admin", {"staff", "customers", "notifications"}), ("staff", {"support"})):
    actual = {route.removeprefix(f"/{area}/") for route in routes if route.startswith(f"/{area}/")}
    require(actual == common | exclusive, f"{area} route set: {actual}")
    require(f"/{area}" in routes, f"Missing /{area}")
    text = read(FE / "Layout" / f"{area.title()}Layout.razor")
    require(f'<AreaAccessGate @key="Nav.Uri" RequiredRole="{area.title()}">' in text, f"{area} guard")
    require(f'<OperationsShell RequiredRole="{area.title()}">' in text, f"{area} shell")

for path in (FE / "Operations").glob("*.razor"):
    require(not re.search(r'^@(page|layout|rendermode)\b', read(path), re.M),
            f"Shared view must not be directly routable: {path.name}")
require("@layout CustomerLayout" in read(FE / "Layout/UserLayout.razor"), "UserLayout is not protected")
require('RequiredRole="Customer"' in read(FE / "Layout/CustomerLayout.razor"), "Customer guard")
for route in ("/", "/cars", "/login", "/register", "/forgot-password", "/reset-password"):
    require(route in routes, f"Public route missing: {route}")
gate = read(FE / "Layout/AreaAccessGate.razor")
for role, endpoint in (("Admin", "admin/session"), ("Staff", "staff/session"), ("Customer", "users/customer-session")):
    require(f'"{role}" => "{endpoint}"' in gate, f"Gate endpoint {role}")
require('canAccess = session?.Role == RequiredRole;' in gate, "Server role must match exactly")
require('else if (!canAccess)' in gate and gate.index('@ChildContent') > gate.index('else if (!canAccess)'), "No page before authorization")
login = read(FE / "Pages/user/Login.razor")
require('"Admin" => "/admin/dashboard"' in login, "Admin login target")
require('"Staff" => "/staff/dashboard"' in login, "Staff login target")
require('/admin/orders' not in read(FE / "Pages/staff/Support.razor"), "Old support link")
require('href="/staff/rentals"' in read(FE / "Pages/staff/Support.razor"), "Staff support link")
for path in (FE / "Operations").glob("*.razor"):
    require('[CascadingParameter(Name = "IsOperationsAdmin")]' not in read(path), "Legacy role cascade")
    require('!IsOperationsAdmin &&' not in read(path), f"Implicit Staff permission in {path.name}")

def action_roles(file, method, role_expr):
    text = read(API / file)
    # Method-level attribute window. Only includes contiguous attributes above the declaration.
    pattern = re.compile(
        r'((?:^[ \t]*\[[^\n]+\]\s*\n)+)[ \t]*public\s+(?:async\s+)?[^\n]+?\b'
        + re.escape(method) + r'\(', re.M)
    matches = pattern.findall(text)
    require(any(f'[Authorize(Roles = {role_expr})]' in attributes for attributes in matches),
            f"{file}.{method}: missing role {role_expr}")

for f, method, role in [
    ("AdminController.cs", "Session", "Admin"),
    ("AdminController.cs", "StaffSession", "Staff"),
    ("UsersController.cs", "CustomerSession", "Customer"),
    ("UsersController.cs", "CreateStaff", "Admin"),
    ("UsersController.cs", "ResetStaffPassword", "Admin"),
    ("AdminController.cs", "ExportReport", "Admin"),
    ("BookingsController.cs", "UpdateStatus", "Staff"),
    ("BookingsController.cs", "ReturnCar", "Staff"),
    ("BookingsController.Handover.cs", "PickupInspection", "Staff"),
    ("BookingsController.Handover.cs", "ReturnWithPhotos", "Staff"),
    ("ContractsController.cs", "ConfirmBooking", "Staff"),
    ("ContractsController.cs", "Create", "Staff"),
    ("ContractsController.cs", "UpdateStatus", "Staff"),
    ("RentalExtensionsController.cs", "Review", "Staff"),
    ("TestDrivesController.cs", "Review", "Staff"),
    ("NotificationsController.cs", "Create", "Admin"),
    ("PaymentsController.VnPayRefund.cs", "RefundViaVnPay", "Admin"),
    ("PaymentsController.VnPayRefund.cs", "ReconcileGatewayRefund", "Admin"),
]:
    action_roles(f, method, f"UserRoles.{role}")
for m in ("Create", "Update", "Delete", "UpdateStatus", "AddImage", "DeleteImage"):
    action_roles("CarsController.cs", m, "UserRoles.Staff")
for m in ("Create", "Update", "Delete"):
    action_roles("CarBrandsController.cs", m, "UserRoles.Staff")
for m in ("GetAll", "GetAssignees", "GetById", "UpdateStatus", "Assign", "AddReply", "CustomerAvatar"):
    action_roles("SupportRequestsController.cs", m, "UserRoles.Staff")
action_roles("UsersController.cs", "ChangeMyPassword", 'UserRoles.Admin + "," + UserRoles.Customer')
action_roles("ReviewsController.cs", "Delete", 'UserRoles.Customer + "," + UserRoles.Admin')
action_roles("ReviewsController.cs", "All", 'UserRoles.Admin + "," + UserRoles.Staff')
reviews = read(API / "ReviewsController.cs")
require('[HttpPut("{id:guid}/reply")]' not in reviews and '[HttpPut("{id:guid}/status")]' not in reviews, "Review moderation endpoints must not exist")
require('[Authorize(Roles = UserRoles.Admin)]' in read(API / "AdminCustomersController.cs"), "Customer management auth")
require('[Authorize(Roles = UserRoles.Admin + "," + UserRoles.Customer)]' in read(API / "NotificationsController.cs"), "Notification auth")
require('payment.Method == "Cash" ? !User.IsInRole(UserRoles.Staff) : !User.IsInRole(UserRoles.Admin)' in read(API / "PaymentsController.cs"), "Refund role guard")
require('p.Method == "Cash" ? !User.IsInRole(UserRoles.Staff) : !User.IsInRole(UserRoles.Admin)' in read(API / "PaymentsController.cs"), "Payment confirmation role guard")
recovery = read(API / "PasswordRecoveryController.cs")
require(recovery.count('u.Role == UserRoles.Customer || (u.Role == UserRoles.Admin && u.EmailConfirmed)') == 2, "Staff recovery must be excluded at issuance and redemption")
print(f"PASS: {checks} static checks, {len(routes)} distinct frontend routes.")
