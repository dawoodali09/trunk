using System.ComponentModel.DataAnnotations;
using Trunk.Web.Domain;
using Trunk.Web.Services;

namespace Trunk.Web.Models;

public sealed class LoginViewModel
{
    [Required(ErrorMessage = "Enter your email or username.")]
    [Display(Name = "Email or username")]
    [StringLength(256)]
    public string Login { get; set; } = string.Empty;

    [Required(ErrorMessage = "Enter your password.")]
    [DataType(DataType.Password)]
    [StringLength(256)]
    public string Password { get; set; } = string.Empty;

    [Display(Name = "Keep me signed in")]
    public bool RememberMe { get; set; }

    public string? ReturnUrl { get; set; }
}

public sealed class SetupViewModel
{
    [Required(ErrorMessage = "Enter the one-time setup token from the server.")]
    [Display(Name = "Setup token")]
    [StringLength(128)]
    public string Token { get; set; } = string.Empty;

    [Required, EmailAddress, StringLength(256)]
    [Display(Name = "Administrator email")]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(100, MinimumLength = 2)]
    [Display(Name = "Display name")]
    public string DisplayName { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), StringLength(256, MinimumLength = 12, ErrorMessage = "Use at least 12 characters.")]
    public string Password { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), Compare(nameof(Password), ErrorMessage = "Passwords do not match.")]
    [Display(Name = "Confirm password")]
    public string ConfirmPassword { get; set; } = string.Empty;
}

public sealed class FilesIndexViewModel
{
    public required PagedResult<StoredFile> Files { get; init; }

    public FileQuery Filter { get; init; } = new();

    public IReadOnlyDictionary<FileKind, int> KindCounts { get; init; } = new Dictionary<FileKind, int>();

    public int LibraryCount => KindCounts.Values.Sum();

    public long UsedBytes { get; init; }

    public long QuotaBytes { get; init; }

    public long MaxFileSizeBytes { get; init; }

    public required IReadOnlyList<string> AllowedExtensions { get; init; }
}

public sealed record StartUploadRequest(
    [Required, StringLength(512)] string FileName,
    [Range(1, long.MaxValue)] long SizeBytes);

public sealed class ErrorViewModel
{
    public string? RequestId { get; set; }

    public int StatusCode { get; set; } = 500;

    public bool ShowRequestId => !string.IsNullOrEmpty(RequestId);
}
