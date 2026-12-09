using Asp.Versioning;
using Fundoo.User.Application.Abstractions;
using Fundoo.User.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Fundoo.User.Api.Controllers;

public record UpdateUserRoleRequest(string Role);

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/users")]
public class UsersController(IUserRepository users) : ControllerBase
{
    private Guid CurrentUserId => Guid.Parse(User.FindFirst("sub")!.Value);

    [HttpGet("me")]
    [Authorize(Policy = "ActiveUser")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var user = await users.FindByIdAsync(CurrentUserId, ct);
        if (user is null)
            return NotFound(new { title = "User not found." });

        return Ok(new
        {
            user.Id,
            user.FirstName,
            user.LastName,
            user.Email,
            user.Role,
            user.IsActive
        });
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(id, ct);
        if (user is null)
            return NotFound(new { title = "User not found." });

        return Ok(new
        {
            user.Id,
            user.FirstName,
            user.LastName,
            user.Email,
            user.Role,
            user.IsActive
        });
    }

    [HttpPut("{id:guid}/role")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> UpdateRole(Guid id, UpdateUserRoleRequest request, CancellationToken ct)
    {
        if (!UserRoles.IsValid(request.Role))
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid role. Allowed values are 'User' or 'Admin'.");

        var user = await users.FindByIdAsync(id, ct);
        if (user is null)
            return NotFound(new { title = "User not found." });

        user.Role = UserRoles.Normalize(request.Role);
        user.UpdatedAtUtc = DateTime.UtcNow;
        await users.SaveChangesAsync(ct);

        return Ok(new { user.Id, user.Email, user.Role });
    }
}
