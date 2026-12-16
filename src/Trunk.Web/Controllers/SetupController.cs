using Trunk.Web.Domain;
using Trunk.Web.Infrastructure;
using Trunk.Web.Models;
using Trunk.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Trunk.Web.Controllers;

[Route("setup")]
[AllowAnonymous]
public sealed class SetupController(
    SetupService setup,
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        if (!await setup.IsSetupRequiredAsync(ct))
        {
            return NotFound();
        }

        return View(new SetupViewModel());
    }

    [HttpPost("")]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    public async Task<IActionResult> Index(SetupViewModel model, CancellationToken ct)
    {
        if (!await setup.IsSetupRequiredAsync(ct))
        {
            return NotFound();
        }

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var result = await setup.CreateInitialAdminAsync(model.Token, model.Email.Trim(), model.DisplayName.Trim(), model.Password, ct);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.Code == "InvalidSetupToken" ? nameof(model.Token) : string.Empty, error.Description);
            }

            return View(model);
        }

        var admin = await userManager.FindByEmailAsync(model.Email.Trim());
        if (admin is not null)
        {
            await signInManager.SignInAsync(admin, isPersistent: false);
        }

        TempData["Success"] = "Welcome to Trunk. Your administrator account is ready.";
        return RedirectToAction("Index", "Files");
    }
}
