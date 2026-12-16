using Trunk.Web.Infrastructure;
using Trunk.Web.Models;
using Trunk.Web.Options;
using Trunk.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Trunk.Web.Controllers;

[Authorize]
[Route("files")]
public sealed class FilesController(
    FileLibraryService library,
    IFileStore store,
    IOptions<StorageOptions> storage) : Controller
{
    public const int PageSize = 24;

    [HttpGet("")]
    public async Task<IActionResult> Index(int page = 1, CancellationToken ct = default)
    {
        var ownerId = User.RequireUserId();
        var files = await library.ListAsync(ownerId, page, PageSize, ct);
        return View(new FilesIndexViewModel
        {
            Files = files,
            UsedBytes = await library.UsedBytesAsync(ownerId, ct),
            QuotaBytes = await library.QuotaBytesAsync(ownerId, storage.Value.UserQuotaBytes, ct),
            MaxFileSizeBytes = storage.Value.MaxFileSizeBytes,
            AllowedExtensions = FileTypePolicy.AllowedExtensions.ToList(),
        });
    }

    /// <summary>Streams the file inline when its type is safe to render in the browser; otherwise forces a download.</summary>
    [HttpGet("{id:guid}/content")]
    public Task<IActionResult> Content(Guid id, CancellationToken ct) => Serve(id, forceDownload: false, ct);

    [HttpGet("{id:guid}/download")]
    public Task<IActionResult> Download(Guid id, CancellationToken ct) => Serve(id, forceDownload: true, ct);

    [HttpPost("{id:guid}/delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (!await library.DeleteAsync(User.RequireUserId(), id, ct))
        {
            return NotFound();
        }

        TempData["Success"] = "File deleted.";
        return RedirectToAction(nameof(Index));
    }

    private async Task<IActionResult> Serve(Guid id, bool forceDownload, CancellationToken ct)
    {
        var file = await library.FindOwnedAsync(User.RequireUserId(), id, ct);
        if (file is null)
        {
            return NotFound();
        }

        var path = store.GetPhysicalPath(file.StorageKey);
        if (!System.IO.File.Exists(path))
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "private, no-store";
        FileTypePolicy.TryGet(file.Extension, out var type);
        if (forceDownload || !type.InlineSafe)
        {
            return PhysicalFile(path, file.ContentType, file.DisplayName, enableRangeProcessing: true);
        }

        return PhysicalFile(path, file.ContentType, enableRangeProcessing: true);
    }
}
