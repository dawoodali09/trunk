namespace Trunk.Web.Domain;

public sealed class UploadSession
{
    public Guid Id { get; set; }

    public string OwnerId { get; set; } = string.Empty;

    public string FileName { get; set; } = string.Empty;

    public string Extension { get; set; } = string.Empty;

    public long ExpectedSizeBytes { get; set; }

    public int ChunkSizeBytes { get; set; }

    public int TotalChunks { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime LastActivityUtc { get; set; }

    public long ExpectedChunkLength(int index) =>
        index < TotalChunks - 1
            ? ChunkSizeBytes
            : ExpectedSizeBytes - ((long)ChunkSizeBytes * (TotalChunks - 1));
}
