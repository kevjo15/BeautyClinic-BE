using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Microsoft.Extensions.Logging;

namespace Application_Layer.Common;

public sealed class ServiceImageUrlResolver : IServiceImageUrlResolver
{
    private readonly IFileService _files;
    private readonly IBusinessScopeAccessor _scopeAccessor;
    private readonly ILogger<ServiceImageUrlResolver> _logger;

    public ServiceImageUrlResolver(
        IFileService files,
        IBusinessScopeAccessor scopeAccessor,
        ILogger<ServiceImageUrlResolver> logger)
    {
        _files = files;
        _scopeAccessor = scopeAccessor;
        _logger = logger;
    }

    public Task<string> ResolveServiceImageAsync(
        Guid serviceId,
        string? storedImageUrl,
        CancellationToken ct)
    {
        var scope = _scopeAccessor.Current;
        return ResolveAsync(
            storedImageUrl,
            (path, token) => _files.GenerateServiceImageReadUrlAsync(
                new ServiceImageOwner(scope.TenantId, scope.OrganizationId, serviceId),
                path,
                token),
            ct);
    }

    public Task<string> ResolveUserAvatarAsync(
        string userId,
        string? storedAvatarUrl,
        CancellationToken ct) =>
        ResolveAsync(
            storedAvatarUrl,
            (path, token) => _files.GenerateUserAvatarReadUrlAsync(
                new UserAvatarOwner(userId),
                path,
                token),
            ct);

    public async Task ApplyAsync(IEnumerable<ServiceDTO> services, CancellationToken ct)
    {
        foreach (var service in services)
            service.ImageUrl = await ResolveServiceImageAsync(service.Id, service.ImageUrl, ct);
    }

    private async Task<string> ResolveAsync(
        string? storedReference,
        Func<string, CancellationToken, Task<string>> generateReadUrl,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(storedReference)) return string.Empty;
        if (OwnedFilePathPolicy.IsExternalUrl(storedReference)) return storedReference;

        try
        {
            return await generateReadUrl(storedReference, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not resolve owned image reference");
            return string.Empty;
        }
    }
}
