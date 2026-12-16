namespace Trunk.Web.Infrastructure;

public static class ClaimsExtensions
{
    public static string RequireUserId(this System.Security.Claims.ClaimsPrincipal user) =>
        user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
        ?? throw new InvalidOperationException("Authenticated user has no identifier claim.");
}

public static class RateLimitPolicies
{
    public const string Auth = "auth";
}
