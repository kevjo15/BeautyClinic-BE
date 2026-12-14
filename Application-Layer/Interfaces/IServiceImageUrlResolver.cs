using Application_Layer.DTOs;

namespace Application_Layer.Interfaces
{
    public interface IServiceImageUrlResolver
    {
        Task<string> ResolveServiceImageAsync(Guid serviceId, string? storedImageUrl, CancellationToken ct);
        Task<string> ResolveUserAvatarAsync(string userId, string? storedAvatarUrl, CancellationToken ct);
        Task ApplyAsync(IEnumerable<ServiceDTO> services, CancellationToken ct);
    }
}
