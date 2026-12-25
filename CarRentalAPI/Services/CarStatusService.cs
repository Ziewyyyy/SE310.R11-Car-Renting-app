using CarRentalAPI.Models;

namespace CarRentalAPI.Services;

internal static class CarStatusService
{
    // Caller persists car changes and notification in its unit of work.
    internal static async Task ApplyAsync(Car car, NotificationPublisher publisher, string status)
    {
        var enteredMaintenance = car.Status != "Maintenance" && status == "Maintenance";
        car.Status = status;
        if (enteredMaintenance)
            foreach (var recipient in await publisher.AdminIdsAsync())
                publisher.Add(recipient, "maintenance", "Xe cần bảo dưỡng",
                    $"Xe {car.Name} ({car.LicensePlate}) đã chuyển sang trạng thái bảo dưỡng.");
    }
}
