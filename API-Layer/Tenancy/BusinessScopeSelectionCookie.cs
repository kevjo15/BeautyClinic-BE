using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace API_Layer.Tenancy;

public sealed class BusinessScopeSelectionCookie
{
    public const string CookieName = "saas.active-location";

    private readonly IDataProtector _protector;

    public BusinessScopeSelectionCookie(IDataProtectionProvider dataProtectionProvider)
    {
        _protector = dataProtectionProvider.CreateProtector(
            "SalonPlatform.BusinessScope.ActiveLocation.v1");
    }

    public Guid? ReadLocationId(HttpContext context, string? authenticatedUserId)
    {
        if (string.IsNullOrWhiteSpace(authenticatedUserId) ||
            !context.Request.Cookies.TryGetValue(CookieName, out var protectedValue) ||
            string.IsNullOrWhiteSpace(protectedValue))
        {
            return null;
        }

        try
        {
            var payload = JsonSerializer.Deserialize<SelectionPayload>(
                _protector.Unprotect(protectedValue));
            return payload is not null &&
                   payload.LocationId != Guid.Empty &&
                   string.Equals(
                       payload.UserId,
                       authenticatedUserId,
                       StringComparison.Ordinal)
                ? payload.LocationId
                : null;
        }
        catch (Exception exception) when (
            exception is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    public void WriteLocation(HttpContext context, string userId, Guid locationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (locationId == Guid.Empty)
        {
            throw new ArgumentException("A location ID is required.", nameof(locationId));
        }

        var value = _protector.Protect(JsonSerializer.Serialize(
            new SelectionPayload(userId, locationId)));
        context.Response.Cookies.Append(CookieName, value, new CookieOptions
        {
            HttpOnly = true,
            Secure = context.Request.IsHttps,
            SameSite = context.Request.IsHttps ? SameSiteMode.None : SameSiteMode.Lax,
            IsEssential = true,
            Path = "/",
        });
    }

    private sealed record SelectionPayload(string UserId, Guid LocationId);
}
