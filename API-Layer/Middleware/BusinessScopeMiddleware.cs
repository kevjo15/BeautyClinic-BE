using System.Security.Claims;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using API_Layer.Tenancy;

namespace API_Layer.Middleware;

public sealed class BusinessScopeMiddleware
{
    private readonly RequestDelegate _next;

    public BusinessScopeMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    // Health-endpoints är anonym infrastruktur utan affärsdata. De får inte
    // bero på scope-uppslag (DB-läsningar) — liveness ska svara även när
    // databasen ligger nere. Repositories förblir fail-closed utan scope.
    private static readonly PathString HealthzPath = new("/healthz");
    private static readonly PathString ReadyPath = new("/ready");

    /// <summary>Filialen besökaren är på, satt av webbklienten ur adressen.</summary>
    public const string BookingLocationHeader = "X-Booking-Location";

    public const string UnknownLocationMessage =
        "Platsen finns inte eller går inte att boka just nu.";

    public async Task InvokeAsync(
        HttpContext context,
        IBusinessScopeResolver resolver,
        IBusinessScopeInitializer initializer,
        BusinessScopeSelectionCookie selectionCookie)
    {
        if (context.Request.Path == HealthzPath || context.Request.Path == ReadyPath)
        {
            await _next(context);
            return;
        }

        var userId = context.User.Identity?.IsAuthenticated == true
            ? context.User.FindFirstValue(ClaimTypes.NameIdentifier)
            : null;
        ResolvedBusinessScope? scope = null;

        // ADR 0023: en klinik med flera filialer serveras från en adress, så
        // besökaren måste kunna säga vilken hon är på. Sluggen kommer från
        // adressfältet och är bara en förfrågan — servern avgör om platsen
        // finns, tillhör den här kliniken och är publicerad.
        var requestedLocation = context.Request.Headers[BookingLocationHeader].ToString();
        if (!string.IsNullOrWhiteSpace(requestedLocation))
        {
            scope = await resolver.ResolvePublicLocationAsync(
                requestedLocation,
                userId,
                context.RequestAborted);

            if (scope is null)
            {
                // Faller medvetet inte tillbaka på standardplatsen. Att tyst
                // boka någon på fel filial är värre än att svara att den inte
                // finns.
                throw new KeyNotFoundException(UnknownLocationMessage);
            }
        }

        var selectedLocationId = scope is null
            ? selectionCookie.ReadLocationId(context, userId)
            : null;
        if (selectedLocationId.HasValue && !string.IsNullOrWhiteSpace(userId))
        {
            scope = await resolver.ResolveLocationAsync(
                userId,
                selectedLocationId.Value,
                context.RequestAborted);
        }

        scope ??= await resolver.ResolveDefaultAsync(userId, context.RequestAborted);
        if (scope is null)
        {
            throw new BusinessScopeUnavailableException(
                "No active default business scope is configured.");
        }

        initializer.Initialize(scope);
        await _next(context);
    }
}

public static class BusinessScopeMiddlewareExtensions
{
    public static IApplicationBuilder UseBusinessScope(this IApplicationBuilder app)
    {
        return app.UseMiddleware<BusinessScopeMiddleware>();
    }
}
