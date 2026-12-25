using CarRentalAPI.Data;
using CarRentalAPI.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;

namespace CarRentalAPI.Controllers;

public record BrandDto(string Name, string? Country);

[ApiController]
[Route("car-brands")]
public class CarBrandsController : ControllerBase
{
    private readonly AppDbContext _db;
    public CarBrandsController(AppDbContext db) => _db = db;

    // Trả thêm CarCount (số xe chưa ngừng hoạt động của hãng)
    [AllowAnonymous]
    [HttpGet]
    public async Task<IActionResult> GetAll() =>
        Ok(await _db.CarBrands.AsNoTracking().OrderBy(b => b.Name)
            .Select(b => new
            {
                b.Id, b.Name, b.Country,
                CarCount = b.Cars.Count(c => c.Status != "Inactive")
            }).ToListAsync());

    
    [Authorize(Roles = UserRoles.Staff)]
    [HttpPost]
    public async Task<IActionResult> Create(BrandDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name)) return BadRequest(new { message = "Tên hãng không được trống." });
        var name = dto.Name.Trim();
        if (await _db.CarBrands.AnyAsync(b => b.Name.ToLower() == name.ToLower()))
            return Conflict(new { message = "Hãng xe đã tồn tại." });
        var b = new CarBrand { Name = name, Country = dto.Country?.Trim() ?? "" };
        _db.CarBrands.Add(b);
        await _db.SaveChangesAsync();
        return Created($"/car-brands/{b.Id}", new { b.Id, b.Name, b.Country });
    }

    [Authorize(Roles = UserRoles.Staff)]
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, BrandDto dto)
    {
        var b = await _db.CarBrands.FindAsync(id);
        if (b == null) return NotFound(new { message = "Không tìm thấy hãng xe." });
        if (string.IsNullOrWhiteSpace(dto.Name)) return BadRequest(new { message = "Tên hãng không được trống." });
        var name = dto.Name.Trim();
        if (await _db.CarBrands.AnyAsync(x => x.Id != id && x.Name.ToLower() == name.ToLower()))
            return Conflict(new { message = "Tên hãng đã tồn tại." });
        b.Name = name; b.Country = dto.Country?.Trim() ?? "";
        await _db.SaveChangesAsync();
        return NoContent();
    }

    // MỚI: xóa hãng (chỉ khi chưa có xe nào thuộc hãng, kể cả xe đã ngừng hoạt động)
    [Authorize(Roles = UserRoles.Staff)]
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var b = await _db.CarBrands.FindAsync(id);
        if (b == null) return NotFound(new { message = "Không tìm thấy hãng xe." });
        if (await _db.Cars.AnyAsync(c => c.BrandId == id))
            return Conflict(new { message = "Hãng xe đang có xe, không thể xóa." });
        _db.CarBrands.Remove(b);
        await _db.SaveChangesAsync();
        return NoContent();
    }
}
