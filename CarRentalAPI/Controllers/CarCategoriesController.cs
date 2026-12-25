using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;

namespace CarRentalAPI.Controllers;

public record CategoryDto(string Name, string? Description);

[ApiController]
[Route("car-categories")]
public class CarCategoriesController : ControllerBase
{
    private readonly AppDbContext _db;
    public CarCategoriesController(AppDbContext db) => _db = db;

    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> GetAll() =>
        Ok(await _db.CarCategories.AsNoTracking().OrderBy(c => c.Name)
            .Select(c => new
            {
                c.Id, c.Name, c.Description,
                CarCount = c.Cars.Count(x => x.Status != "Inactive")
            }).ToListAsync());


    [Authorize(Roles = UserRoles.Staff)]
    [HttpPost]
    public async Task<IActionResult> Create(CategoryDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name)) return BadRequest(new { message = "Tên loại không được trống." });
        var name = dto.Name.Trim();
        if (await _db.CarCategories.AnyAsync(c => c.Name.ToLower() == name.ToLower()))
            return Conflict(new { message = "Loại xe đã tồn tại." });
        var c = new CarCategory { Name = name, Description = dto.Description?.Trim() ?? "" };
        _db.CarCategories.Add(c);
        await _db.SaveChangesAsync();
        return Created($"/car-categories/{c.Id}", new { c.Id, c.Name, c.Description });
    }

    [Authorize(Roles = UserRoles.Staff)]
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, CategoryDto dto)
    {
        var c = await _db.CarCategories.FindAsync(id);
        if (c == null) return NotFound(new { message = "Không tìm thấy loại xe." });
        if (string.IsNullOrWhiteSpace(dto.Name)) return BadRequest(new { message = "Tên loại không được trống." });
        var name = dto.Name.Trim();
        if (await _db.CarCategories.AnyAsync(x => x.Id != id && x.Name.ToLower() == name.ToLower()))
            return Conflict(new { message = "Tên loại đã tồn tại." });
        c.Name = name; c.Description = dto.Description?.Trim() ?? "";
        await _db.SaveChangesAsync();
        return NoContent();
    }

    // MỚI: xóa loại xe (chỉ khi chưa có xe nào thuộc loại)
    [Authorize(Roles = UserRoles.Staff)]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var c = await _db.CarCategories.FindAsync(id);
        if (c == null) return NotFound(new { message = "Không tìm thấy loại xe." });
        if (await _db.Cars.AnyAsync(x => x.CategoryId == id))
            return Conflict(new { message = "Loại xe đang có xe, không thể xóa." });
        _db.CarCategories.Remove(c);
        await _db.SaveChangesAsync();
        return NoContent();
    }
}
