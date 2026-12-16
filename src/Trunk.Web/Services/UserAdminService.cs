using Trunk.Web.Data;
using Trunk.Web.Domain;
using Trunk.Web.Models;
using Trunk.Web.Options;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Trunk.Web.Services;

public sealed record AdminResult(bool Succeeded, IReadOnlyList<string> Errors, string? UserId = null)
{
    public static AdminResult Ok(string? userId = null) => new(true, [], userId);

    public static AdminResult Fail(params string[] errors) => new(false, errors);

    public static AdminResult From(IdentityResult result) =>
        result.Succeeded ? Ok() : new(false, result.Errors.Select(e => e.Description).ToList());
}

/// <summary>Administrator-only user management. Callers must already be authorised as <see cref="Roles.Admin"/>.</summary>
public sealed class UserAdminService(
    AppDbContext db,
    UserManager<ApplicationUser> users,
    IFileStore store,
    IOptions<StorageOptions> storage,
    TimeProvider clock,
    ILogger<UserAdminService> logger)
{
    public const int PageSize = 25;

    public long DefaultQuotaBytes => storage.Value.UserQuotaBytes;

    public async Task<PagedResult<UserListItem>> ListAsync(string? search, int page, CancellationToken ct)
    {
        page = Math.Max(1, page);
        var query = db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToUpperInvariant();
            query = query.Where(u =>
                u.NormalizedEmail!.Contains(term) ||
                u.NormalizedUserName!.Contains(term) ||
                u.DisplayName.ToUpper().Contains(term));
        }

        var total = await query.CountAsync(ct);
        var pageUsers = await query
            .OrderBy(u => u.DisplayName).ThenBy(u => u.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .ToListAsync(ct);

        var ids = pageUsers.Select(u => u.Id).ToList();
        var usage = await db.Files.Where(f => ids.Contains(f.OwnerId))
            .GroupBy(f => f.OwnerId)
            .Select(g => new { OwnerId = g.Key, Bytes = g.Sum(f => f.SizeBytes), Count = g.Count() })
            .ToDictionaryAsync(x => x.OwnerId, ct);
        var adminIds = (await AdminIdsAsync(ct)).ToHashSet();
        var now = clock.GetUtcNow();

        var items = pageUsers.Select(u =>
        {
            usage.TryGetValue(u.Id, out var used);
            return new UserListItem(
                u.Id, u.UserName ?? string.Empty, u.Email ?? string.Empty, u.DisplayName,
                adminIds.Contains(u.Id), u.IsDisabled, u.LockoutEnd > now,
                used?.Bytes ?? 0, QuotaPolicy.Effective(u.StorageQuotaBytes, DefaultQuotaBytes), u.StorageQuotaBytes,
                used?.Count ?? 0, u.CreatedUtc, u.LastSignInUtc);
        }).ToList();

        return new PagedResult<UserListItem>(items, page, PageSize, total);
    }

    public async Task<EditUserViewModel?> GetForEditAsync(string id, string currentUserId, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null)
        {
            return null;
        }

        var model = new EditUserViewModel
        {
            Id = user.Id,
            UserName = user.UserName ?? string.Empty,
            Email = user.Email ?? string.Empty,
            DisplayName = user.DisplayName,
            IsDisabled = user.IsDisabled,
            IsAdmin = await users.IsInRoleAsync(user, Roles.Admin),
            IsLockedOut = await users.IsLockedOutAsync(user),
            IsSelf = user.Id == currentUserId,
            DefaultQuotaBytes = DefaultQuotaBytes,
            UsedBytes = await db.Files.Where(f => f.OwnerId == id).SumAsync(f => (long?)f.SizeBytes, ct) ?? 0,
            FileCount = await db.Files.CountAsync(f => f.OwnerId == id, ct),
        };
        model.SetQuotaFrom(user.StorageQuotaBytes);
        return model;
    }

    public async Task<AdminResult> CreateAsync(CreateUserViewModel model, string actorId)
    {
        var email = model.Email.Trim();
        var user = new ApplicationUser
        {
            UserName = string.IsNullOrWhiteSpace(model.UserName) ? email : model.UserName.Trim(),
            Email = email,
            EmailConfirmed = true,
            DisplayName = model.DisplayName.Trim(),
            CreatedUtc = clock.GetUtcNow().UtcDateTime,
            StorageQuotaBytes = model.ToQuotaBytes(),
        };

        var created = await users.CreateAsync(user, model.Password);
        if (!created.Succeeded)
        {
            return AdminResult.From(created);
        }

        var roles = await users.AddToRolesAsync(user, model.IsAdmin ? [Roles.User, Roles.Admin] : [Roles.User]);
        if (!roles.Succeeded)
        {
            await users.DeleteAsync(user);
            return AdminResult.From(roles);
        }

        logger.LogInformation("Admin {ActorId} created user {UserId} (admin: {IsAdmin}, quota: {Quota}).",
            actorId, user.Id, model.IsAdmin, user.StorageQuotaBytes?.ToString() ?? "default");
        return AdminResult.Ok(user.Id);
    }

    public async Task<AdminResult> UpdateAsync(EditUserViewModel model, string actorId, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(model.Id);
        if (user is null)
        {
            return AdminResult.Fail("User not found.");
        }

        var wasAdmin = await users.IsInRoleAsync(user, Roles.Admin);
        var losesAdminAccess = wasAdmin && (!model.IsAdmin || model.IsDisabled);
        if (user.Id == actorId && losesAdminAccess)
        {
            return AdminResult.Fail("You cannot remove your own administrator access or disable your own account.");
        }

        if (losesAdminAccess && await ActiveAdminCountAsync(ct) <= 1)
        {
            return AdminResult.Fail("At least one active administrator is required.");
        }

        var disabling = model.IsDisabled && !user.IsDisabled;
        user.Email = model.Email.Trim();
        user.DisplayName = model.DisplayName.Trim();
        user.IsDisabled = model.IsDisabled;
        user.StorageQuotaBytes = model.ToQuotaBytes();

        var updated = await users.UpdateAsync(user);
        if (!updated.Succeeded)
        {
            return AdminResult.From(updated);
        }

        if (model.IsAdmin != wasAdmin)
        {
            var roleChange = model.IsAdmin
                ? await users.AddToRoleAsync(user, Roles.Admin)
                : await users.RemoveFromRoleAsync(user, Roles.Admin);
            if (!roleChange.Succeeded)
            {
                return AdminResult.From(roleChange);
            }
        }

        if (disabling || model.IsAdmin != wasAdmin)
        {
            // Ends existing sessions (or refreshes role claims) at the next security-stamp validation.
            await users.UpdateSecurityStampAsync(user);
        }

        logger.LogInformation("Admin {ActorId} updated user {UserId} (admin: {IsAdmin}, disabled: {IsDisabled}, quota: {Quota}).",
            actorId, user.Id, model.IsAdmin, user.IsDisabled, user.StorageQuotaBytes?.ToString() ?? "default");
        return AdminResult.Ok(user.Id);
    }

    public async Task<AdminResult> ResetPasswordAsync(string id, string newPassword, string actorId)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null)
        {
            return AdminResult.Fail("User not found.");
        }

        var token = await users.GeneratePasswordResetTokenAsync(user);
        var result = await users.ResetPasswordAsync(user, token, newPassword);
        if (result.Succeeded)
        {
            await users.SetLockoutEndDateAsync(user, null);
            await users.ResetAccessFailedCountAsync(user);
            logger.LogInformation("Admin {ActorId} reset the password for user {UserId}.", actorId, user.Id);
        }

        return AdminResult.From(result);
    }

    public async Task<AdminResult> UnlockAsync(string id, string actorId)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null)
        {
            return AdminResult.Fail("User not found.");
        }

        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        logger.LogInformation("Admin {ActorId} unlocked user {UserId}.", actorId, user.Id);
        return AdminResult.Ok(user.Id);
    }

    /// <summary>
    /// Permanently deletes the account and every file it owns. The caller must type the user's email to confirm.
    /// </summary>
    public async Task<AdminResult> DeleteAsync(string id, string? confirmEmail, string actorId, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null)
        {
            return AdminResult.Fail("User not found.");
        }

        if (user.Id == actorId)
        {
            return AdminResult.Fail("You cannot delete your own account.");
        }

        if (!string.Equals(confirmEmail?.Trim(), user.Email, StringComparison.OrdinalIgnoreCase))
        {
            return AdminResult.Fail("Type the user's email address exactly to confirm deletion.");
        }

        if (await users.IsInRoleAsync(user, Roles.Admin) && !user.IsDisabled && await ActiveAdminCountAsync(ct) <= 1)
        {
            return AdminResult.Fail("At least one active administrator is required.");
        }

        var keys = await db.Files.Where(f => f.OwnerId == id).Select(f => f.StorageKey).ToListAsync(ct);
        IdentityResult? deleted = null;
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Files.Where(f => f.OwnerId == id).ExecuteDeleteAsync(ct);
            deleted = await users.DeleteAsync(user);
            if (deleted.Succeeded)
            {
                await tx.CommitAsync(ct);
            }
        });

        if (deleted is not { Succeeded: true })
        {
            return deleted is null ? AdminResult.Fail("The user could not be deleted.") : AdminResult.From(deleted);
        }

        var orphaned = 0;
        foreach (var key in keys)
        {
            try
            {
                await store.DeleteAsync(key, ct);
            }
            catch (IOException ex)
            {
                orphaned++;
                logger.LogWarning(ex, "Content {StorageKey} of deleted user {UserId} could not be removed.", key, id);
            }
        }

        logger.LogInformation("Admin {ActorId} deleted user {UserId} and {FileCount} files ({Orphaned} contents left on disk).",
            actorId, id, keys.Count, orphaned);
        return AdminResult.Ok();
    }

    private async Task<List<string>> AdminIdsAsync(CancellationToken ct) =>
        await (from ur in db.UserRoles
               join r in db.Roles on ur.RoleId equals r.Id
               where r.Name == Roles.Admin
               select ur.UserId).ToListAsync(ct);

    private async Task<int> ActiveAdminCountAsync(CancellationToken ct)
    {
        var adminIds = await AdminIdsAsync(ct);
        return await db.Users.CountAsync(u => adminIds.Contains(u.Id) && !u.IsDisabled, ct);
    }
}
