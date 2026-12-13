using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Infrastructure_Layer.Storage;

public sealed class AzureBlobFileService : IFileService
{
    private readonly BlobServiceClient _blobServiceClient;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AzureBlobFileService> _logger;
    private readonly IMemoryCache _cache;

    public AzureBlobFileService(
        BlobServiceClient blobServiceClient,
        IConfiguration configuration,
        ILogger<AzureBlobFileService> logger,
        IMemoryCache cache)
    {
        _blobServiceClient = blobServiceClient;
        _configuration = configuration;
        _logger = logger;
        _cache = cache;
    }

    private static readonly HashSet<string> AllowedExtensions = [".jpg", ".jpeg", ".png", ".webp"];
    private static readonly HashSet<string> AllowedContentTypes = ["image/jpeg", "image/png", "image/webp"];

    public async Task<(string blobPath, string sasUrl)> UploadServiceImageAsync(
        ServiceImageOwner owner,
        FileUploadRequest file,
        CancellationToken ct)
    {
        var ext = ValidateImage(file, "service image");
        var container = GetContainerName();
        var containerClient = _blobServiceClient.GetBlobContainerClient(container);
        await containerClient.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);

        var blobName = OwnedFilePathPolicy.CreateServiceBlobName(owner, Guid.NewGuid(), ext);
        var blobClient = containerClient.GetBlobClient(blobName);

        try
        {
            await UploadAsync(blobClient, file, ct);
            var blobPath = $"{container}/{blobName}";
            var sasUrl = await GenerateServiceImageReadUrlAsync(owner, blobPath, ct);
            _logger.LogInformation("Uploaded service image to {BlobPath} ({SizeBytes} bytes)", blobPath, file.Content.Length);
            return (blobPath, sasUrl);
        }
        catch (Exception ex)
        {
            await TryDeleteNewBlobAsync(blobClient);
            _logger.LogError(ex, "Failed to upload service image to container {Container}", container);
            throw;
        }
    }

    public async Task<(string blobPath, string sasUrl)> UploadUserAvatarAsync(
        UserAvatarOwner owner,
        FileUploadRequest file,
        CancellationToken ct)
    {
        ValidateImage(file, "avatar");
        var container = GetContainerName();
        var containerClient = _blobServiceClient.GetBlobContainerClient(container);
        await containerClient.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);

        var blobName = OwnedFilePathPolicy.CreateAvatarBlobName(owner);
        var blobClient = containerClient.GetBlobClient(blobName);

        try
        {
            await UploadAsync(blobClient, file, ct);
            var blobPath = $"{container}/{blobName}";
            _cache.Remove($"sas:{blobPath}");
            var sasUrl = await GenerateUserAvatarReadUrlAsync(owner, blobPath, ct);
            _logger.LogInformation("Uploaded avatar to {BlobPath} ({SizeBytes} bytes)", blobPath, file.Content.Length);
            return (blobPath, sasUrl);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to upload avatar for user {UserId}", owner.UserId);
            throw;
        }
    }

    public async Task<(string blobPath, string sasUrl)> UploadOrganizationLogoAsync(
        OrganizationLogoOwner owner,
        FileUploadRequest file,
        CancellationToken ct)
    {
        var ext = ValidateImage(file, "organization logo");
        var container = GetContainerName();
        var containerClient = _blobServiceClient.GetBlobContainerClient(container);
        await containerClient.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: ct);
        var blobName = OwnedFilePathPolicy.CreateOrganizationLogoBlobName(owner, Guid.NewGuid(), ext);
        var blobClient = containerClient.GetBlobClient(blobName);
        try
        {
            await UploadAsync(blobClient, file, ct);
            var blobPath = $"{container}/{blobName}";
            return (blobPath, await GenerateOrganizationLogoReadUrlAsync(owner, blobPath, ct));
        }
        catch
        {
            await TryDeleteNewBlobAsync(blobClient);
            throw;
        }
    }

    public Task<string> GenerateServiceImageReadUrlAsync(
        ServiceImageOwner owner,
        string blobPath,
        CancellationToken ct)
    {
        OwnedFilePathPolicy.EnsureServiceReference(owner, blobPath);
        return GenerateReadUrlAsync(blobPath);
    }

    public Task<string> GenerateUserAvatarReadUrlAsync(
        UserAvatarOwner owner,
        string blobPath,
        CancellationToken ct)
    {
        OwnedFilePathPolicy.EnsureAvatarReference(owner, blobPath);
        return GenerateReadUrlAsync(blobPath);
    }

    public Task<string> GenerateOrganizationLogoReadUrlAsync(
        OrganizationLogoOwner owner,
        string blobPath,
        CancellationToken ct)
    {
        OwnedFilePathPolicy.EnsureOrganizationLogoReference(owner, blobPath);
        return GenerateReadUrlAsync(blobPath);
    }

    public Task DeleteServiceImageAsync(ServiceImageOwner owner, string blobPath, CancellationToken ct)
    {
        OwnedFilePathPolicy.EnsureServiceReference(owner, blobPath);
        return DeleteOwnedAsync(blobPath, ct);
    }

    public Task DeleteUserAvatarAsync(UserAvatarOwner owner, string blobPath, CancellationToken ct)
    {
        OwnedFilePathPolicy.EnsureAvatarReference(owner, blobPath);
        return DeleteOwnedAsync(blobPath, ct);
    }

    public Task DeleteOrganizationLogoAsync(
        OrganizationLogoOwner owner,
        string blobPath,
        CancellationToken ct)
    {
        OwnedFilePathPolicy.EnsureOrganizationLogoReference(owner, blobPath);
        return DeleteOwnedAsync(blobPath, ct);
    }

    private async Task DeleteOwnedAsync(string blobPath, CancellationToken ct)
    {
        var (containerName, blobName) = ParseBlobPath(blobPath);
        var containerClient = _blobServiceClient.GetBlobContainerClient(containerName);
        await containerClient.GetBlobClient(blobName).DeleteIfExistsAsync(cancellationToken: ct);
        _cache.Remove($"sas:{blobPath}");
    }

    private Task<string> GenerateReadUrlAsync(string blobPath)
    {
        var cacheKey = $"sas:{blobPath}";
        if (_cache.TryGetValue(cacheKey, out string? cached) && cached is not null)
            return Task.FromResult(cached);

        try
        {
            var (containerName, blobName) = ParseBlobPath(blobPath);
            var blobClient = _blobServiceClient.GetBlobContainerClient(containerName).GetBlobClient(blobName);
            var lifetimeMinutes = GetSasLifetimeMinutes();
            var builder = new BlobSasBuilder
            {
                BlobContainerName = containerName,
                BlobName = blobName,
                Resource = "b",
                ExpiresOn = DateTimeOffset.UtcNow.AddMinutes(lifetimeMinutes),
                Protocol = _configuration.GetValue("Storage:AllowHttpSas", false)
                    ? SasProtocol.HttpsAndHttp
                    : SasProtocol.Https
            };

            builder.SetPermissions(BlobSasPermissions.Read);
            var sasUrl = blobClient.GenerateSasUri(builder).ToString();
            _cache.Set(cacheKey, sasUrl, TimeSpan.FromMinutes(lifetimeMinutes / 2));
            return Task.FromResult(sasUrl);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate SAS URL for blob path {BlobPath}", blobPath);
            throw;
        }
    }

    private async Task TryDeleteNewBlobAsync(BlobClient blob)
    {
        try { await blob.DeleteIfExistsAsync(cancellationToken: CancellationToken.None); }
        catch (Exception exception) { _logger.LogWarning(exception, "Could not clean up newly uploaded blob {BlobName}", blob.Name); }
    }

    private static async Task UploadAsync(BlobClient blobClient, FileUploadRequest file, CancellationToken ct)
    {
        await using var stream = new MemoryStream(file.Content, writable: false);
        await blobClient.UploadAsync(stream, overwrite: true, cancellationToken: ct);
        await blobClient.SetHttpHeadersAsync(
            new BlobHttpHeaders { ContentType = file.ContentType },
            cancellationToken: ct);
    }

    private string ValidateImage(FileUploadRequest file, string kind)
    {
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!AllowedExtensions.Contains(ext) || !AllowedContentTypes.Contains(file.ContentType.ToLowerInvariant()))
        {
            _logger.LogWarning("Rejected {FileKind} upload for unsupported file type: {FileName} ({ContentType})", kind, file.FileName, file.ContentType);
            throw new InvalidOperationException("Only image files (jpg, png, webp) are allowed.");
        }

        return ext;
    }

    private string GetContainerName() =>
        _configuration["Storage:ServiceImagesContainer"] ?? "service-images";

    private int GetSasLifetimeMinutes() =>
        _configuration.GetValue<int>("Storage:SasExpiryMinutes", 60);

    private static (string Container, string BlobName) ParseBlobPath(string blobPath)
    {
        var separatorIndex = blobPath.IndexOf('/');
        if (separatorIndex <= 0 || separatorIndex == blobPath.Length - 1)
            throw new InvalidOperationException("Blob path must be stored as '<container>/<blobName>'.");

        return (blobPath[..separatorIndex], blobPath[(separatorIndex + 1)..]);
    }
}
