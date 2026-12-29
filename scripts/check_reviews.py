"""Offline regression checks for the vehicle-first review flow.
Run: python scripts/check_reviews.py
These checks do not replace integration tests against a running API.
"""
from pathlib import Path

root = Path(__file__).resolve().parents[1]
def read(path):
    return (root / path).read_text(encoding="utf-8-sig")

controller = read("CarRentalAPI/Controllers/ReviewsController.cs")
cars = read("CarRentalAPI/Controllers/CarsController.cs")
view = read("CarRentalFE/Components/Shared/Operations/ReviewView.razor")
customer = read("CarRentalFE/Components/Pages/User/Reviews.razor")
service = read("CarRentalFE/Services/ReviewApiService.cs")
dto = read("CarRentalFE/Models/ReviewDtos.cs")

assert 'new { r.Id, r.BookingId, r.CarId, r.CustomerId,' in controller
assert 'LicensePlate = _db.Cars' in controller and 'public string LicensePlate' in dto
assert '.GroupBy(r => r.CarId)' in view
assert 'r.CarId == SelectedCarId' in view
assert 'publicReviews.Average(r => r.Rating)' in view
assert 'Reviews.Average(' not in view.replace('publicReviews.Average(', '')
assert 'r.Status != "Hidden"' in view
assert 'Status = "Approved"' in controller
assert '.SetProperty(r => r.Status, "Approved")' in controller
assert 'r.CarId == carId && r.Status != "Hidden"' in controller
assert cars.count('r.CarId == c.Id && r.Status != "Hidden"') == 3
assert 'r.Status == "Approved"' not in cars
assert '/reply' not in controller and '/status' not in controller
assert 'ReplyAsync' not in service and 'ChangeStatusAsync' not in service
assert 'Chờ duyệt' not in view and 'Lưu và gửi duyệt' not in customer
assert '[Authorize(Roles = UserRoles.Customer + "," + UserRoles.Admin)]' in controller
assert '(isAdmin || r.CustomerId == userId)' in controller
assert '[Authorize(Roles = UserRoles.Admin + "," + UserRoles.Staff)]' in controller
assert 'if (!IsOperationsAdmin || Deleting || DeleteId != id) return;' in view
assert 'b.CustomerId == userId && b.Status == "Completed"' in controller
print("PASS: vehicle grouping, publication, legacy visibility and review permission source checks.")
