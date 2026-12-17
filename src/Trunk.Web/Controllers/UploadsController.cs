using Trunk.Web.Infrastructure;
using Trunk.Web.Models;
using Trunk.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Trunk.Web.Controllers;

[ApiController]
[Authorize]
[Route("api/uploads")]
public sealed class UploadsController(UploadService uploads, IHostApplicationLifetime lifetime) : ControllerBase
{
    [HttpPost("")]
    public async Task<IActionResult> Start([FromBody] StartUploadRequest request, CancellationToken ct)
    {
        var outcome = await uploads.StartAsync(User.RequireUserId(), request.FileName, request.SizeBytes, ct);
        if (!outcome.Succeeded)
        {
            return Failure(outcome.Error, outcome.Message);
        }

        var session = outcome.Value!;
        return StatusCode(StatusCodes.Status201Created, new
        {
            uploadId = session.UploadId,
            chunkSize = session.ChunkSizeBytes,
            totalChunks = session.TotalChunks,
        });
    }

    [HttpPut("{uploadId:guid}/chunks/{index:int}")]
    [RequestSizeLimit(16 * 1024 * 1024)]
    public async Task<IActionResult> Chunk(Guid uploadId, int index, CancellationToken ct)
    {
        var outcome = await uploads.WriteChunkAsync(User.RequireUserId(), uploadId, index, Request.Body, ct);
        return outcome.Succeeded
            ? Ok(new { index = outcome.Value })
            : Failure(outcome.Error, outcome.Message);
    }

    /// <summary>
    /// Assembling a very large file can take longer than the CDN allows for one request, so the work is tied to the
    /// app's lifetime rather than the request: it finishes even if the client gets a timeout and switches to polling <see cref="Status"/>.
    /// </summary>
    [HttpPost("{uploadId:guid}/complete")]
    public async Task<IActionResult> Complete(Guid uploadId)
    {
        var outcome = await uploads.CompleteAsync(User.RequireUserId(), uploadId, lifetime.ApplicationStopping);
        if (outcome.Error == UploadError.InProgress)
        {
            return Accepted(new { state = "finalising" });
        }

        if (!outcome.Succeeded)
        {
            return Failure(outcome.Error, outcome.Message);
        }

        var file = outcome.Value!;
        return Ok(new { state = "complete", id = file.Id, name = file.DisplayName, sizeBytes = file.SizeBytes });
    }

    [HttpGet("{uploadId:guid}")]
    public async Task<IActionResult> Status(Guid uploadId, CancellationToken ct)
    {
        var status = await uploads.StatusAsync(User.RequireUserId(), uploadId, ct);
        return status switch
        {
            null => NotFound(),
            { State: UploadState.Complete, File: { } file } => Ok(new { state = "complete", id = file.Id, name = file.DisplayName, sizeBytes = file.SizeBytes }),
            { State: UploadState.Finalising } => Ok(new { state = "finalising" }),
            _ => Ok(new { state = "uploading" }),
        };
    }

    [HttpDelete("{uploadId:guid}")]
    public async Task<IActionResult> Abort(Guid uploadId, CancellationToken ct) =>
        await uploads.AbortAsync(User.RequireUserId(), uploadId, ct) ? NoContent() : NotFound();

    private ObjectResult Failure(UploadError error, string? message)
    {
        var status = error switch
        {
            UploadError.NotFound => StatusCodes.Status404NotFound,
            UploadError.TooLarge => StatusCodes.Status413PayloadTooLarge,
            UploadError.QuotaExceeded => StatusCodes.Status507InsufficientStorage,
            UploadError.TooManySessions => StatusCodes.Status429TooManyRequests,
            UploadError.Incomplete => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        };

        return Problem(detail: message, statusCode: status, title: error.ToString());
    }
}
