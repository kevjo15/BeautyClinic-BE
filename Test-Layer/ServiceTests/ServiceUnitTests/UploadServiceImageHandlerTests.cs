using Application_Layer.Commands.ServiceCommands.UploadServiceImage;
using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using Domain_Layer.Models;
using FakeItEasy;
using Microsoft.Extensions.Logging.Abstractions;

namespace Test_Layer.ServiceTests.ServiceUnitTests;

[TestFixture]
public sealed class UploadServiceImageHandlerTests
{
    private static readonly FileUploadRequest ValidFile =
        new("service.png", "image/png", [1, 2, 3]);

    private IServiceRepository _repository = null!;
    private IFileService _files = null!;
    private ICatalogAuthorizationService _authorization = null!;
    private UploadServiceImageHandler _handler = null!;
    private ResolvedBusinessScope _scope = null!;

    [SetUp]
    public void SetUp()
    {
        _repository = A.Fake<IServiceRepository>();
        _files = A.Fake<IFileService>();
        _authorization = A.Fake<ICatalogAuthorizationService>();
        _scope = new ResolvedBusinessScope(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null, null, null);
        var scopeAccessor = A.Fake<IBusinessScopeAccessor>();
        A.CallTo(() => scopeAccessor.Current).Returns(_scope);
        _handler = new UploadServiceImageHandler(
            _repository,
            _files,
            _authorization,
            scopeAccessor,
            NullLogger<UploadServiceImageHandler>.Instance);
    }

    [Test]
    public void Handle_WhenScopedCatalogAuthorizationFails_DoesNotReadOrUpload()
    {
        A.CallTo(() => _authorization.EnsureCanManageCatalog())
            .Throws(new BusinessAccessDeniedException("membership required"));

        Assert.ThrowsAsync<BusinessAccessDeniedException>(() => _handler.Handle(
            new UploadServiceImageCommand(Guid.NewGuid(), ValidFile), CancellationToken.None));

        A.CallTo(() => _repository.GetServiceByIdAsync(A<Guid>._)).MustNotHaveHappened();
        A.CallTo(() => _files.UploadServiceImageAsync(
                A<ServiceImageOwner>._, A<FileUploadRequest>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenScopedServiceDoesNotExist_ReturnsNotFoundWithoutUpload()
    {
        var serviceId = Guid.NewGuid();
        A.CallTo(() => _repository.GetServiceByIdAsync(serviceId)).Returns((ServiceModel?)null);

        var result = await _handler.Handle(
            new UploadServiceImageCommand(serviceId, ValidFile), CancellationToken.None);

        Assert.That(result.FailureType, Is.EqualTo(OperationFailureType.NotFound));
        A.CallTo(() => _files.UploadServiceImageAsync(
                A<ServiceImageOwner>._, A<FileUploadRequest>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task Handle_WhenScopedServiceExists_UsesExactOwnerAndReturnsCurrentContract()
    {
        var service = ScopedService();
        A.CallTo(() => _repository.GetServiceByIdAsync(service.Id)).Returns(service);
        A.CallTo(() => _files.UploadServiceImageAsync(
                MatchingOwner(service.Id), ValidFile, A<CancellationToken>._))
            .Returns(("images/generated.png", "https://signed.example/image"));
        A.CallTo(() => _repository.UpdateServiceAsync(service))
            .Returns(OperationResult<ServiceModel>.Success(service));

        var result = await _handler.Handle(
            new UploadServiceImageCommand(service.Id, ValidFile), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.True);
            Assert.That(service.ImageUrl, Is.EqualTo("images/generated.png"));
            Assert.That(result.Data!.ImageBlobPath, Is.EqualTo("images/generated.png"));
            Assert.That(result.Data.ImageSasUrl, Is.EqualTo("https://signed.example/image"));
        });
    }

    [Test]
    public async Task Handle_WhenPersistenceFails_RestoresOldReferenceAndDeletesNewBlob()
    {
        var service = ScopedService("images/services/old.png");
        A.CallTo(() => _repository.GetServiceByIdAsync(service.Id)).Returns(service);
        A.CallTo(() => _files.UploadServiceImageAsync(
                MatchingOwner(service.Id), ValidFile, A<CancellationToken>._))
            .Returns(("images/new.png", "https://signed.example/new"));
        A.CallTo(() => _repository.UpdateServiceAsync(service))
            .Returns(OperationResult<ServiceModel>.Failure("database rejected update"));

        var result = await _handler.Handle(
            new UploadServiceImageCommand(service.Id, ValidFile), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Successful, Is.False);
            Assert.That(service.ImageUrl, Is.EqualTo("images/services/old.png"));
        });
        A.CallTo(() => _files.DeleteServiceImageAsync(
                MatchingOwner(service.Id), "images/new.png", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task Handle_WhenReplacementPersists_DeletesPreviousOwnedBlob()
    {
        var service = ScopedService("images/services/old.png");
        A.CallTo(() => _repository.GetServiceByIdAsync(service.Id)).Returns(service);
        A.CallTo(() => _files.UploadServiceImageAsync(
                MatchingOwner(service.Id), ValidFile, A<CancellationToken>._))
            .Returns(("images/new.png", "https://signed.example/new"));
        A.CallTo(() => _repository.UpdateServiceAsync(service))
            .Returns(OperationResult<ServiceModel>.Success(service));

        var result = await _handler.Handle(
            new UploadServiceImageCommand(service.Id, ValidFile), CancellationToken.None);

        Assert.That(result.Successful, Is.True);
        A.CallTo(() => _files.DeleteServiceImageAsync(
                MatchingOwner(service.Id), "images/services/old.png", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public void Thrown_save_with_cancelled_request_still_cleans_new_blob_and_keeps_old_reference()
    {
        var service = ScopedService("images/old.png");
        A.CallTo(() => _repository.GetServiceByIdAsync(service.Id)).Returns(service);
        A.CallTo(() => _files.UploadServiceImageAsync(MatchingOwner(service.Id), ValidFile, A<CancellationToken>._))
            .Returns(("images/new.png", "https://signed.example/new"));
        A.CallTo(() => _repository.UpdateServiceAsync(service)).ThrowsAsync(new InvalidOperationException("db down"));
        Assert.ThrowsAsync<InvalidOperationException>(() => _handler.Handle(
            new UploadServiceImageCommand(service.Id, ValidFile), new CancellationToken(canceled: true)));
        Assert.That(service.ImageUrl, Is.EqualTo("images/old.png"));
        A.CallTo(() => _files.DeleteServiceImageAsync(MatchingOwner(service.Id), "images/new.png", CancellationToken.None))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _files.DeleteServiceImageAsync(MatchingOwner(service.Id), "images/old.png", A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    private ServiceModel ScopedService(string imageUrl = "") => new()
    {
        Id = Guid.NewGuid(),
        TenantId = _scope.TenantId,
        OrganizationId = _scope.OrganizationId,
        Name = "Scoped service",
        ImageUrl = imageUrl
    };

    private ServiceImageOwner MatchingOwner(Guid serviceId) =>
        A<ServiceImageOwner>.That.Matches(owner =>
            owner.TenantId == _scope.TenantId &&
            owner.OrganizationId == _scope.OrganizationId &&
            owner.ServiceId == serviceId);
}
