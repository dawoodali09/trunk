using System.Text.RegularExpressions;
using Trunk.Web.Options;
using Microsoft.Extensions.Options;

namespace Trunk.Web.Services;

public interface IFileStore
{
    /// <summary>Moves a fully written temporary file into permanent storage and returns its opaque key.</summary>
    Task<string> CommitAsync(string sourcePath, CancellationToken cancellationToken);

    /// <summary>Copies an external file into permanent storage (used by the legacy importer).</summary>
    Task<string> ImportCopyAsync(string sourcePath, CancellationToken cancellationToken);

    /// <summary>Resolves a key to a physical path; throws for any key that is not a well-formed store key.</summary>
    string GetPhysicalPath(string key);

    Task DeleteAsync(string key, CancellationToken cancellationToken);
}

public sealed partial class LocalFileStore : IFileStore
{
    private readonly string _root;
    private readonly TimeProvider _clock;

    public LocalFileStore(IOptions<StorageOptions> options, IHostEnvironment env, TimeProvider clock)
    {
        _root = PathResolver.Resolve(env.ContentRootPath, options.Value.RootPath);
        _clock = clock;
        Directory.CreateDirectory(_root);
    }

    public Task<string> CommitAsync(string sourcePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = NewKey();
        var target = GetPhysicalPath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(sourcePath, target, overwrite: false);
        return Task.FromResult(key);
    }

    public async Task<string> ImportCopyAsync(string sourcePath, CancellationToken cancellationToken)
    {
        var key = NewKey();
        var target = GetPhysicalPath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await source.CopyToAsync(destination, cancellationToken);
        return key;
    }

    public string GetPhysicalPath(string key)
    {
        if (string.IsNullOrEmpty(key) || !KeyPattern().IsMatch(key))
        {
            throw new ArgumentException("Invalid storage key.", nameof(key));
        }

        var full = Path.GetFullPath(Path.Combine(_root, key.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException("Invalid storage key.", nameof(key));
        }

        return full;
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        var path = GetPhysicalPath(key);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    private string NewKey()
    {
        var now = _clock.GetUtcNow();
        return $"{now:yyyy}/{now:MM}/{Guid.NewGuid():N}";
    }

    [GeneratedRegex("^[0-9]{4}/[0-9]{2}/[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
}

public static class PathResolver
{
    public static string Resolve(string contentRoot, string configured)
    {
        var path = Path.IsPathRooted(configured) ? configured : Path.Combine(contentRoot, configured);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
}
