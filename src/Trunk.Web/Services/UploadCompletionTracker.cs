using System.Collections.Concurrent;

namespace Trunk.Web.Services;

/// <summary>
/// Uploads currently being assembled. Assembling a very large file can outlast the CDN's request timeout (D-024),
/// so the work continues after the client disconnects; this registry stops a retry, abort or cleanup from
/// interfering while it runs. In-memory is enough for a single instance and is naturally cleared by a restart.
/// </summary>
public sealed class UploadCompletionTracker
{
    private readonly ConcurrentDictionary<Guid, byte> _inFlight = new();

    public bool TryBegin(Guid uploadId) => _inFlight.TryAdd(uploadId, 0);

    public void End(Guid uploadId) => _inFlight.TryRemove(uploadId, out _);

    public bool IsInProgress(Guid uploadId) => _inFlight.ContainsKey(uploadId);
}
