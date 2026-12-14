using Application_Layer.DTOs;
using Application_Layer.Common;

namespace Application_Layer.Interfaces
{
    public interface IFileService
    {
        Task<(string blobPath, string sasUrl)> UploadServiceImageAsync(ServiceImageOwner owner, FileUploadRequest file, CancellationToken ct);
        Task<(string blobPath, string sasUrl)> UploadUserAvatarAsync(UserAvatarOwner owner, FileUploadRequest file, CancellationToken ct);
        Task<(string blobPath, string sasUrl)> UploadOrganizationLogoAsync(OrganizationLogoOwner owner, FileUploadRequest file, CancellationToken ct);
        Task<string> GenerateServiceImageReadUrlAsync(ServiceImageOwner owner, string blobPath, CancellationToken ct);
        Task<string> GenerateUserAvatarReadUrlAsync(UserAvatarOwner owner, string blobPath, CancellationToken ct);
        Task<string> GenerateOrganizationLogoReadUrlAsync(OrganizationLogoOwner owner, string blobPath, CancellationToken ct);
        Task DeleteServiceImageAsync(ServiceImageOwner owner, string blobPath, CancellationToken ct);
        Task DeleteUserAvatarAsync(UserAvatarOwner owner, string blobPath, CancellationToken ct);
        Task DeleteOrganizationLogoAsync(OrganizationLogoOwner owner, string blobPath, CancellationToken ct);
    }
}
