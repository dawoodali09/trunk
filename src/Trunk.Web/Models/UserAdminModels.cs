using System.ComponentModel.DataAnnotations;
using Trunk.Web.Services;

namespace Trunk.Web.Models;

public enum QuotaMode
{
    Default,
    Unlimited,
    Custom,
}

public sealed record UserListItem(
    string Id,
    string UserName,
    string Email,
    string DisplayName,
    bool IsAdmin,
    bool IsDisabled,
    bool IsLockedOut,
    long UsedBytes,
    long EffectiveQuotaBytes,
    long? StorageQuotaBytes,
    int FileCount,
    DateTime CreatedUtc,
    DateTime? LastSignInUtc);

public sealed class UserListViewModel
{
    public required PagedResult<UserListItem> Users { get; init; }

    public string? Search { get; init; }

    public long DefaultQuotaBytes { get; init; }

    public string? CurrentUserId { get; init; }
}

/// <summary>Quota fields shared by the create and edit forms.</summary>
public abstract class UserQuotaFormBase : IValidatableObject
{
    public const double MaxQuotaGb = 1_000_000;

    [Display(Name = "Storage quota")]
    public QuotaMode QuotaMode { get; set; } = QuotaMode.Default;

    [Display(Name = "Quota (GB)")]
    [Range(0.01, MaxQuotaGb, ErrorMessage = "Enter a quota between 0.01 GB and 1,000,000 GB.")]
    public double? QuotaGb { get; set; }

    [Display(Name = "Administrator")]
    public bool IsAdmin { get; set; }

    /// <summary>Shown in the form so admins know what "system default" means.</summary>
    public long DefaultQuotaBytes { get; set; }

    public long? ToQuotaBytes() => QuotaMode switch
    {
        QuotaMode.Unlimited => 0,
        QuotaMode.Custom => (long)Math.Round(QuotaGb!.Value * 1024 * 1024 * 1024),
        _ => null,
    };

    public void SetQuotaFrom(long? storageQuotaBytes)
    {
        (QuotaMode, QuotaGb) = storageQuotaBytes switch
        {
            null => (QuotaMode.Default, (double?)null),
            0 => (QuotaMode.Unlimited, null),
            var b => (QuotaMode.Custom, Math.Round(b.Value / (1024d * 1024 * 1024), 2)),
        };
    }

    public virtual IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (QuotaMode == QuotaMode.Custom && QuotaGb is null)
        {
            yield return new ValidationResult("Enter the quota in GB.", [nameof(QuotaGb)]);
        }
    }
}

public sealed class CreateUserViewModel : UserQuotaFormBase
{
    [Required, EmailAddress, StringLength(256)]
    public string Email { get; set; } = string.Empty;

    [Display(Name = "Username (optional)")]
    [StringLength(64, MinimumLength = 3)]
    [RegularExpression(@"^[A-Za-z0-9._@+-]+$", ErrorMessage = "Use letters, numbers and . _ @ + - only.")]
    public string? UserName { get; set; }

    [Required, StringLength(100, MinimumLength = 2)]
    [Display(Name = "Display name")]
    public string DisplayName { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), StringLength(256, MinimumLength = 12, ErrorMessage = "Use at least 12 characters.")]
    [Display(Name = "Temporary password")]
    public string Password { get; set; } = string.Empty;
}

public sealed class EditUserViewModel : UserQuotaFormBase
{
    public string Id { get; set; } = string.Empty;

    public string UserName { get; set; } = string.Empty;

    [Required, EmailAddress, StringLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required, StringLength(100, MinimumLength = 2)]
    [Display(Name = "Display name")]
    public string DisplayName { get; set; } = string.Empty;

    [Display(Name = "Account disabled")]
    public bool IsDisabled { get; set; }

    public long UsedBytes { get; set; }

    public int FileCount { get; set; }

    public bool IsLockedOut { get; set; }

    public bool IsSelf { get; set; }
}

public sealed class ResetPasswordViewModel
{
    public string Id { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), StringLength(256, MinimumLength = 12, ErrorMessage = "Use at least 12 characters.")]
    [Display(Name = "New password")]
    public string NewPassword { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), Compare(nameof(NewPassword), ErrorMessage = "Passwords do not match.")]
    [Display(Name = "Confirm new password")]
    public string ConfirmPassword { get; set; } = string.Empty;
}

public sealed class ChangePasswordViewModel
{
    [Required, DataType(DataType.Password)]
    [Display(Name = "Current password")]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), StringLength(256, MinimumLength = 12, ErrorMessage = "Use at least 12 characters.")]
    [Display(Name = "New password")]
    public string NewPassword { get; set; } = string.Empty;

    [Required, DataType(DataType.Password), Compare(nameof(NewPassword), ErrorMessage = "Passwords do not match.")]
    [Display(Name = "Confirm new password")]
    public string ConfirmPassword { get; set; } = string.Empty;
}
