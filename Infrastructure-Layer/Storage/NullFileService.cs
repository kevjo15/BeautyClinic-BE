using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;

namespace Infrastructure_Layer.Storage;

public sealed class NullFileService : IFileService
{
    public Task<(string blobPath, string sasUrl)> UploadServiceImageAsync(
        ServiceImageOwner owner,
        FileUploadRequest file,
        CancellationToken ct) =>
        throw new InvalidOperationException("Storage is not configured for service image uploads.");

    public Task<(string blobPath, string sasUrl)> UploadUserAvatarAsync(
        UserAvatarOwner owner,
        FileUploadRequest file,
        CancellationToken ct) =>
        throw new InvalidOperationException("Storage is not configured for avatar uploads.");

    public Task<(string blobPath, string sasUrl)> UploadOrganizationLogoAsync(
        OrganizationLogoOwner owner,
        FileUploadRequest file,
        CancellationToken ct) =>
        throw new InvalidOperationException("Storage is not configured for organization logo uploads.");

    public Task<string> GenerateServiceImageReadUrlAsync(
        ServiceImageOwner owner,
        string blobPath,
        CancellationToken ct)
    {
        OwnedFilePathPolicy.EnsureServiceReference(owner, blobPath);
        return Task.FromResult(blobPath);
    }

    public Task<string> GenerateUserAvatarReadUrlAsync(
        UserAvatarOwner owner,
        string blobPath,
        CancellationToken ct)
    {
        OwnedFilePathPolicy.EnsureAvatarReference(owner, blobPath);
        return Task.FromResult(blobPath);
    }

    public Task<string> GenerateOrganizationLogoReadUrlAsync(
        OrganizationLogoOwner owner,
        string blobPath,
        CancellationToken ct)
    {
        OwnedFilePathPolicy.EnsureOrganizationLogoReference(owner, blobPath);
        return Task.FromResult(blobPath);
    }

    public Task DeleteServiceImageAsync(ServiceImageOwner owner, string blobPath, CancellationToken ct)
    {
        OwnedFilePathPolicy.EnsureServiceReference(owner, blobPath);
        return Task.CompletedTask;
    }

    public Task DeleteUserAvatarAsync(UserAvatarOwner owner, string blobPath, CancellationToken ct)
    {
        OwnedFilePathPolicy.EnsureAvatarReference(owner, blobPath);
        return Task.CompletedTask;
    }

    public Task DeleteOrganizationLogoAsync(
        OrganizationLogoOwner owner,
        string blobPath,
        CancellationToken ct)
    {
        OwnedFilePathPolicy.EnsureOrganizationLogoReference(owner, blobPath);
        return Task.CompletedTask;
    }
}
