using Microsoft.AspNetCore.Identity;

namespace Trunk.Web.Domain;

public sealed class ApplicationUser : IdentityUser
{
    public string DisplayName { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; }

    public DateTime? LastSignInUtc { get; set; }

    /// <summary>Storage quota in bytes. <c>null</c> uses the system default; <c>0</c> means unlimited.</summary>
    public long? StorageQuotaBytes { get; set; }

    /// <summary>Disabled accounts cannot sign in; existing sessions end at the next security-stamp check.</summary>
    public bool IsDisabled { get; set; }
}
