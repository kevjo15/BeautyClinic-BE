using System.Security.Claims;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using API_Layer.Tenancy;
using Microsoft.AspNetCore.SignalR;

namespace API_Layer.Hubs;

public sealed class BusinessScopeHubFilter : IHubFilter
{
    private readonly IBusinessScopeResolver _resolver;
    private readonly IBusinessScopeInitializer _initializer;
    private readonly BusinessScopeSelectionCookie _selectionCookie;

    public BusinessScopeHubFilter(
        IBusinessScopeResolver resolver,
        IBusinessScopeInitializer initializer,
        BusinessScopeSelectionCookie selectionCookie)
    {
        _resolver = resolver;
        _initializer = initializer;
        _selectionCookie = selectionCookie;
    }

    public async ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext invocationContext,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        await EnsureScopeAsync(invocationContext.Context);
        return await next(invocationContext);
    }

    public async Task OnConnectedAsync(
        HubLifetimeContext context,
        Func<HubLifetimeContext, Task> next)
    {
        await EnsureScopeAsync(context.Context);
        await next(context);
    }

    public Task OnDisconnectedAsync(
        HubLifetimeContext context,
        Exception? exception,
        Func<HubLifetimeContext, Exception?, Task> next)
    {
        return next(context, exception);
    }

    private async Task EnsureScopeAsync(HubCallerContext context)
    {
        if (_initializer.IsInitialized)
        {
            return;
        }

        var userId = context.User?.Identity?.IsAuthenticated == true
            ? context.User.FindFirstValue(ClaimTypes.NameIdentifier)
            : null;
        ResolvedBusinessScope? scope = null;
        var httpContext = context.GetHttpContext();
        var selectedLocationId = httpContext is null
            ? null
            : _selectionCookie.ReadLocationId(httpContext, userId);
        if (selectedLocationId.HasValue && !string.IsNullOrWhiteSpace(userId))
        {
            scope = await _resolver.ResolveLocationAsync(
                userId,
                selectedLocationId.Value,
                context.ConnectionAborted);
        }

        scope ??= await _resolver.ResolveDefaultAsync(userId, context.ConnectionAborted);
        if (scope is null)
        {
            throw new BusinessScopeUnavailableException(
                "No active default business scope is configured for the hub connection.");
        }

        _initializer.Initialize(scope);
    }
}
