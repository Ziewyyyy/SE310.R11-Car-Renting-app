using CarRentalAPI.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CarRentalAPI.Controllers;

[ApiController]
[Route("staff")]
[Authorize(Roles = UserRoles.Staff)]
public class StaffSessionController : ControllerBase
{
    [HttpGet("session")]
    public IActionResult StaffSession() => Ok(new { role = UserRoles.Staff, isAdmin = false });
}
