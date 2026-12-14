using Application_Layer.Common;
using Application_Layer.DTOs;
using Azure.Storage.Blobs;
using Infrastructure_Layer.Storage;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Test_Layer.Integration;

/// <summary>
/// Kontraktstest mot den riktiga Azure Blob-adaptern via Azurite (ADR 0010:s
/// kvarstående gap). Sätt ELSA_AZURITE_STORAGE till en Azurite-connection-string
/// för att köra; annars hoppas fallen över explicit. En unik container skapas
/// per körning och tas bort efteråt.
/// </summary>
[TestFixture]
public sealed class AzureBlobStorageContractTests
{
    private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private BlobServiceClient _client = null!;
    private string _containerName = null!;
    private AzureBlobFileService _service = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        var connectionString = Environment.GetEnvironmentVariable("ELSA_AZURITE_STORAGE");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Ignore(
                "Set ELSA_AZURITE_STORAGE to an Azurite connection string to run blob adapter contract tests.");
        }

        _client = new BlobServiceClient(connectionString);
        _containerName = $"contract{Guid.NewGuid():N}";
        _service = CreateService(allowHttpSas: true);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        if (_client != null)
        {
            await _client.GetBlobContainerClient(_containerName).DeleteIfExistsAsync();
        }
    }

    private AzureBlobFileService CreateService(bool allowHttpSas)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:ServiceImagesContainer"] = _containerName,
            ["Storage:AllowHttpSas"] = allowHttpSas ? "true" : null,
        }).Build();

        return new AzureBlobFileService(
            _client,
            configuration,
            NullLogger<AzureBlobFileService>.Instance,
            new MemoryCache(new MemoryCacheOptions()));
    }

    private static FileUploadRequest PngUpload() => new("contract.png", "image/png", PngBytes);

    [Test]
    public async Task Service_image_upload_persists_exact_owner_namespace_and_sas_read_returns_content()
    {
        var owner = new ServiceImageOwner(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var (blobPath, sasUrl) = await _service.UploadServiceImageAsync(owner, PngUpload(), CancellationToken.None);

        var expectedPrefix =
            $"{_containerName}/tenants/{owner.TenantId:N}/organizations/{owner.OrganizationId:N}/services/{owner.ServiceId:N}/images/";
        Assert.Multiple(() =>
        {
            Assert.That(blobPath, Does.StartWith(expectedPrefix));
            Assert.That(blobPath, Does.EndWith(".png"));
        });

        using var httpClient = new HttpClient();
        var downloaded = await httpClient.GetByteArrayAsync(sasUrl);
        Assert.That(downloaded, Is.EqualTo(PngBytes), "SAS-läsning ska returnera exakt uppladdat innehåll");
    }

    [Test]
    public async Task Owner_mismatch_on_new_format_reference_fails_before_azure_and_leaves_blob_intact()
    {
        var owner = new ServiceImageOwner(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var foreignOwner = new ServiceImageOwner(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var (blobPath, _) = await _service.UploadServiceImageAsync(owner, PngUpload(), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(
                () => _service.GenerateServiceImageReadUrlAsync(foreignOwner, blobPath, CancellationToken.None),
                Throws.TypeOf<UnauthorizedAccessException>());
            Assert.That(
                () => _service.DeleteServiceImageAsync(foreignOwner, blobPath, CancellationToken.None),
                Throws.TypeOf<UnauthorizedAccessException>());
        });

        var blobName = blobPath[(_containerName.Length + 1)..];
        var exists = await _client.GetBlobContainerClient(_containerName).GetBlobClient(blobName).ExistsAsync();
        Assert.That(exists.Value, Is.True, "fel ägare får inte kunna påverka objektet");
    }

    [Test]
    public async Task Sas_protocol_restriction_follows_configuration()
    {
        var owner = new ServiceImageOwner(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (blobPath, _) = await _service.UploadServiceImageAsync(owner, PngUpload(), CancellationToken.None);

        var httpsOnlyService = CreateService(allowHttpSas: false);
        var httpsOnlyUrl = await httpsOnlyService.GenerateServiceImageReadUrlAsync(
            owner, blobPath, CancellationToken.None);
        var emulatorService = CreateService(allowHttpSas: true);
        var emulatorUrl = await emulatorService.GenerateServiceImageReadUrlAsync(
            owner, blobPath, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(httpsOnlyUrl, Does.Contain("spr=https"),
                "produktionsdefault ska begränsa SAS till HTTPS");
            Assert.That(httpsOnlyUrl, Does.Not.Contain("spr=https,http"));
            Assert.That(emulatorUrl, Does.Contain("spr=https,http"),
                "endast explicit AllowHttpSas öppnar HTTP-undantaget");
        });
    }

    [Test]
    public async Task Delete_with_correct_owner_removes_blob_and_avatar_roundtrip_works()
    {
        var owner = new ServiceImageOwner(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (servicePath, _) = await _service.UploadServiceImageAsync(owner, PngUpload(), CancellationToken.None);
        await _service.DeleteServiceImageAsync(owner, servicePath, CancellationToken.None);

        var serviceBlobName = servicePath[(_containerName.Length + 1)..];
        var serviceExists = await _client.GetBlobContainerClient(_containerName)
            .GetBlobClient(serviceBlobName).ExistsAsync();

        var avatarOwner = new UserAvatarOwner(Guid.NewGuid().ToString());
        var (avatarPath, avatarSas) = await _service.UploadUserAvatarAsync(
            avatarOwner, PngUpload(), CancellationToken.None);
        using var httpClient = new HttpClient();
        var avatarBytes = await httpClient.GetByteArrayAsync(avatarSas);
        await _service.DeleteUserAvatarAsync(avatarOwner, avatarPath, CancellationToken.None);
        var avatarExists = await _client.GetBlobContainerClient(_containerName)
            .GetBlobClient($"avatars/{avatarOwner.UserId}").ExistsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(serviceExists.Value, Is.False, "korrekt ägare ska kunna ta bort sitt objekt");
            Assert.That(avatarPath, Is.EqualTo($"{_containerName}/avatars/{avatarOwner.UserId}"));
            Assert.That(avatarBytes, Is.EqualTo(PngBytes));
            Assert.That(avatarExists.Value, Is.False);
        });
    }
}
