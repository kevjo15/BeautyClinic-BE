using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using FakeItEasy;
using Microsoft.Extensions.Logging.Abstractions;

namespace Test_Layer.ServiceTests.ServiceUnitTests;

[TestFixture]
public class ServiceImageUrlResolverTests
{
    private IFileService _fileService = null!;
    private ServiceImageUrlResolver _resolver = null!;
    private ResolvedBusinessScope _scope = null!;

    [SetUp]
    public void SetUp()
    {
        _fileService = A.Fake<IFileService>();
        _scope = new ResolvedBusinessScope(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null, null, null);
        var scopeAccessor = A.Fake<IBusinessScopeAccessor>();
        A.CallTo(() => scopeAccessor.Current).Returns(_scope);
        _resolver = new ServiceImageUrlResolver(
            _fileService,
            scopeAccessor,
            NullLogger<ServiceImageUrlResolver>.Instance);
    }

    [Test]
    public async Task ResolveServiceImage_WhenValueIsEmpty_ReturnsEmptyWithoutStorage()
    {
        var result = await _resolver.ResolveServiceImageAsync(Guid.NewGuid(), "", CancellationToken.None);
        Assert.That(result, Is.Empty);
        A.CallTo(() => _fileService.GenerateServiceImageReadUrlAsync(
                A<ServiceImageOwner>._, A<string>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task ResolveServiceImage_WhenValueIsLegacyFullUrl_ReturnsItUnchanged()
    {
        const string legacyUrl = "http://127.0.0.1:10000/devstoreaccount1/services/old.png";
        var result = await _resolver.ResolveServiceImageAsync(Guid.NewGuid(), legacyUrl, CancellationToken.None);
        Assert.That(result, Is.EqualTo(legacyUrl));
        A.CallTo(() => _fileService.GenerateServiceImageReadUrlAsync(
                A<ServiceImageOwner>._, A<string>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task ResolveServiceImage_UsesServerScopeAndServiceOwner()
    {
        var serviceId = Guid.NewGuid();
        A.CallTo(() => _fileService.GenerateServiceImageReadUrlAsync(
                A<ServiceImageOwner>.That.Matches(owner =>
                    owner.TenantId == _scope.TenantId &&
                    owner.OrganizationId == _scope.OrganizationId &&
                    owner.ServiceId == serviceId),
                "images/services/a.png",
                A<CancellationToken>._))
            .Returns("https://signed-url");

        var result = await _resolver.ResolveServiceImageAsync(
            serviceId, "images/services/a.png", CancellationToken.None);

        Assert.That(result, Is.EqualTo("https://signed-url"));
    }

    [Test]
    public async Task ResolveServiceImage_WhenStorageRejectsOwner_ReturnsEmpty()
    {
        A.CallTo(() => _fileService.GenerateServiceImageReadUrlAsync(
                A<ServiceImageOwner>._, A<string>._, A<CancellationToken>._))
            .Throws(new UnauthorizedAccessException("wrong owner"));

        var result = await _resolver.ResolveServiceImageAsync(
            Guid.NewGuid(), "images/not-owned.png", CancellationToken.None);

        Assert.That(result, Is.Empty);
    }

    [Test]
    public async Task ApplyAsync_ResolvesEveryServiceInPlace()
    {
        var serviceId = Guid.NewGuid();
        var dtos = new List<ServiceDTO>
        {
            new() { Id = serviceId, Name = "Botox", ImageUrl = "images/services/a.png" },
            new() { Id = Guid.NewGuid(), Name = "Konsultation", ImageUrl = "" }
        };
        A.CallTo(() => _fileService.GenerateServiceImageReadUrlAsync(
                A<ServiceImageOwner>.That.Matches(owner => owner.ServiceId == serviceId),
                "images/services/a.png",
                A<CancellationToken>._))
            .Returns("https://signed-url");

        await _resolver.ApplyAsync(dtos, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(dtos[0].ImageUrl, Is.EqualTo("https://signed-url"));
            Assert.That(dtos[1].ImageUrl, Is.Empty);
        });
    }

    [Test]
    public async Task ResolveUserAvatar_UsesPlatformUserOwner()
    {
        A.CallTo(() => _fileService.GenerateUserAvatarReadUrlAsync(
                A<UserAvatarOwner>.That.Matches(owner => owner.UserId == "user-1"),
                "images/avatars/user-1",
                A<CancellationToken>._))
            .Returns("https://signed-avatar");

        var result = await _resolver.ResolveUserAvatarAsync(
            "user-1", "images/avatars/user-1", CancellationToken.None);

        Assert.That(result, Is.EqualTo("https://signed-avatar"));
    }
}
