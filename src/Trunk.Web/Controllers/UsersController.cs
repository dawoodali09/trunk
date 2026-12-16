using Trunk.Web.Domain;
using Trunk.Web.Infrastructure;
using Trunk.Web.Models;
using Trunk.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Trunk.Web.Controllers;

[Authorize(Roles = Roles.Admin)]
[Route("admin/users")]
public sealed class UsersController(UserAdminService admin) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(string? q, int page = 1, CancellationToken ct = default) =>
        View(new UserListViewModel
        {
            Users = await admin.ListAsync(q, page, ct),
            Search = q,
            DefaultQuotaBytes = admin.DefaultQuotaBytes,
            CurrentUserId = User.RequireUserId(),
        });

    [HttpGet("new")]
    public IActionResult Create() => View(new CreateUserViewModel { DefaultQuotaBytes = admin.DefaultQuotaBytes });

    [HttpPost("new")]
    public async Task<IActionResult> Create(CreateUserViewModel model)
    {
        model.DefaultQuotaBytes = admin.DefaultQuotaBytes;
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var result = await admin.CreateAsync(model, User.RequireUserId());
        if (!result.Succeeded)
        {
            AddErrors(result);
            return View(model);
        }

        TempData["Success"] = $"User {model.Email} was created.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> Edit(string id, CancellationToken ct)
    {
        var model = await admin.GetForEditAsync(id, User.RequireUserId(), ct);
        return model is null ? NotFound() : View(model);
    }

    [HttpPost("{id}")]
    public async Task<IActionResult> Edit(string id, EditUserViewModel model, CancellationToken ct)
    {
        model.Id = id;
        if (!ModelState.IsValid)
        {
            return await RedisplayAsync(model, ct);
        }

        var result = await admin.UpdateAsync(model, User.RequireUserId(), ct);
        if (!result.Succeeded)
        {
            AddErrors(result);
            return await RedisplayAsync(model, ct);
        }

        TempData["Success"] = "Changes saved.";
        return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpPost("{id}/password")]
    public async Task<IActionResult> ResetPassword(string id, ResetPasswordViewModel model)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage));
            return RedirectToAction(nameof(Edit), new { id });
        }

        var result = await admin.ResetPasswordAsync(id, model.NewPassword, User.RequireUserId());
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded
            ? "Password reset. Share the new password with the user over a secure channel."
            : string.Join(" ", result.Errors);
        return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpPost("{id}/unlock")]
    public async Task<IActionResult> Unlock(string id)
    {
        var result = await admin.UnlockAsync(id, User.RequireUserId());
        TempData[result.Succeeded ? "Success" : "Error"] = result.Succeeded ? "Account unlocked." : string.Join(" ", result.Errors);
        return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpPost("{id}/delete")]
    public async Task<IActionResult> Delete(string id, string? confirmEmail, CancellationToken ct)
    {
        var result = await admin.DeleteAsync(id, confirmEmail, User.RequireUserId(), ct);
        if (!result.Succeeded)
        {
            TempData["Error"] = string.Join(" ", result.Errors);
            return RedirectToAction(nameof(Edit), new { id });
        }

        TempData["Success"] = "User and all their files were deleted.";
        return RedirectToAction(nameof(Index));
    }

    private async Task<IActionResult> RedisplayAsync(EditUserViewModel posted, CancellationToken ct)
    {
        var current = await admin.GetForEditAsync(posted.Id, User.RequireUserId(), ct);
        if (current is null)
        {
            return NotFound();
        }

        posted.UserName = current.UserName;
        posted.UsedBytes = current.UsedBytes;
        posted.FileCount = current.FileCount;
        posted.IsLockedOut = current.IsLockedOut;
        posted.IsSelf = current.IsSelf;
        posted.DefaultQuotaBytes = current.DefaultQuotaBytes;
        return View(nameof(Edit), posted);
    }

    private void AddErrors(AdminResult result)
    {
        foreach (var error in result.Errors)
        {
            ModelState.AddModelError(string.Empty, error);
        }
    }
}
