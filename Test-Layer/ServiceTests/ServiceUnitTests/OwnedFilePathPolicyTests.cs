using Application_Layer.Common;

namespace Test_Layer.ServiceTests.ServiceUnitTests;

[TestFixture]
public sealed class OwnedFilePathPolicyTests
{
    [Test]
    public void CreateServiceBlobName_ContainsExactOwnerNamespace()
    {
        var owner = new ServiceImageOwner(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var fileId = Guid.NewGuid();

        var name = OwnedFilePathPolicy.CreateServiceBlobName(owner, fileId, ".png");

        Assert.That(name, Is.EqualTo(
            $"tenants/{owner.TenantId:N}/organizations/{owner.OrganizationId:N}/services/{owner.ServiceId:N}/images/{fileId:N}.png"));
    }

    [Test]
    public void EnsureServiceReference_WhenNewNamespaceHasWrongTenant_Throws()
    {
        var owner = new ServiceImageOwner(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var wrongPath =
            $"images/tenants/{Guid.NewGuid():N}/organizations/{owner.OrganizationId:N}/services/{owner.ServiceId:N}/images/{Guid.NewGuid():N}.png";

        Assert.Throws<UnauthorizedAccessException>(() =>
            OwnedFilePathPolicy.EnsureServiceReference(owner, wrongPath));
    }

    [Test]
    public void EnsureServiceReference_AllowsLegacyPathFromAuthorizedService()
    {
        var owner = new ServiceImageOwner(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Assert.DoesNotThrow(() =>
            OwnedFilePathPolicy.EnsureServiceReference(owner, "images/services/legacy.png"));
    }

    [Test]
    public void EnsureAvatarReference_WhenUserDoesNotMatch_Throws()
    {
        Assert.Throws<UnauthorizedAccessException>(() =>
            OwnedFilePathPolicy.EnsureAvatarReference(
                new UserAvatarOwner("user-1"),
                "images/avatars/user-2"));
    }

    [Test]
    public void CreateOrganizationLogoBlobName_ContainsExactOwnerNamespace()
    {
        var owner = new OrganizationLogoOwner(Guid.NewGuid(), Guid.NewGuid());
        var fileId = Guid.NewGuid();

        var name = OwnedFilePathPolicy.CreateOrganizationLogoBlobName(owner, fileId, ".webp");

        Assert.That(name, Is.EqualTo(
            $"tenants/{owner.TenantId:N}/organizations/{owner.OrganizationId:N}/branding/{fileId:N}.webp"));
    }

    [Test]
    public void EnsureOrganizationLogoReference_WhenOrganizationDoesNotMatch_Throws()
    {
        var owner = new OrganizationLogoOwner(Guid.NewGuid(), Guid.NewGuid());
        var wrongPath =
            $"images/tenants/{owner.TenantId:N}/organizations/{Guid.NewGuid():N}/branding/{Guid.NewGuid():N}.png";

        Assert.Throws<UnauthorizedAccessException>(() =>
            OwnedFilePathPolicy.EnsureOrganizationLogoReference(owner, wrongPath));
    }
}
