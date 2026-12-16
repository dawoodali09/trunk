using Trunk.Web.Infrastructure;
using Trunk.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Trunk.Web.Controllers;

/// <summary>Keeps every URL of the original File Manager working so bookmarks and shared links don't break.</summary>
public sealed class LegacyRedirectController(FileLibraryService library) : Controller
{
    public const string LegacyUploadPrefix = "~/UploadMediaFiles/";

    [AllowAnonymous]
    [HttpGet("media-files")]
    [HttpGet("Home/MediaFiles")]
    public IActionResult MediaFiles() => RedirectToActionPermanent("Index", "Files");

    [AllowAnonymous]
    [HttpGet("Home/Login")]
    public IActionResult Login() => RedirectToActionPermanent("Login", "Account");

    [AllowAnonymous]
    [HttpGet("Home/Logout")]
    public IActionResult Logout() => RedirectToActionPermanent("Index", "Home");

    [AllowAnonymous]
    [HttpGet("Home")]
    [HttpGet("Home/Index")]
    public IActionResult Home() => RedirectToActionPermanent("Index", "Home");

    [AllowAnonymous]
    [HttpGet("about-us")]
    [HttpGet("Home/About")]
    public IActionResult About() => RedirectToActionPermanent("About", "Home");

    [AllowAnonymous]
    [HttpGet("contact-us")]
    [HttpGet("Home/Contact")]
    public IActionResult Contact() => RedirectToActionPermanent("Contact", "Home");

    /// <summary>Old direct file links resolve to the imported copy, but only for its owner.</summary>
    [Authorize]
    [HttpGet("UploadMediaFiles/{name}")]
    public async Task<IActionResult> LegacyFile(string name, CancellationToken ct)
    {
        var id = await library.FindOwnedByLegacyPathAsync(User.RequireUserId(), LegacyUploadPrefix + name, ct);
        return id is null ? NotFound() : RedirectToAction("Content", "Files", new { id });
    }
}
