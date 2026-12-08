using System.Security.Claims;
using Inventory.Domain.Common;

namespace Inventory.Api.Auth;

public static class ClaimsPrincipalExtensions
{
    public static Guid GetUserId(this ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);

        var rawSub = user.FindFirstValue("sub")
            ?? user.FindFirstValue(ClaimTypes.NameIdentifier);

        if (string.IsNullOrWhiteSpace(rawSub) || !Guid.TryParse(rawSub, out var userId))
        {
            throw new UnauthorizedDomainException("Token subject claim ('sub') is missing or not a valid UUID.");
        }

        return userId;
    }

    public static string GetActorId(this ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);

        var actor = user.FindFirstValue("sub")
            ?? user.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? user.FindFirstValue("email")
            ?? user.FindFirstValue(ClaimTypes.Email);

        if (string.IsNullOrWhiteSpace(actor))
        {
            throw new UnauthorizedDomainException("Token does not contain a valid actor identifier.");
        }

        return actor;
    }

    public static bool IsAdmin(this ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);

        return user.IsInRole("ADMIN")
            || user.Claims.Any(c =>
                (string.Equals(c.Type, ClaimTypes.Role, StringComparison.Ordinal)
                    || string.Equals(c.Type, "roles", StringComparison.Ordinal))
                && string.Equals(c.Value, "ADMIN", StringComparison.OrdinalIgnoreCase));
    }
}
