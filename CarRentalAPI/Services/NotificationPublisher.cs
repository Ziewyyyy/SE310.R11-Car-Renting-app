using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.EntityFrameworkCore;

namespace CarRentalAPI.Services;

// Append notifications to the current EF Core unit of work; caller commits with SaveChangesAsync().
public sealed class NotificationPublisher
{
    private readonly AppDbContext _db;
    public NotificationPublisher(AppDbContext db) => _db = db;

    public void Add(Guid userId, string type, string title, string message) =>
        _db.Notifications.Add(new Notification
        {
            UserId = userId,
            Type = type,
            Content = title + "\n" + message
        });

    public Task<Guid[]> AdminIdsAsync() => _db.Users.AsNoTracking()
        .Where(x => x.Role == UserRoles.Admin || x.Role == UserRoles.Staff)
        .Select(x => x.Id).ToArrayAsync();
}
