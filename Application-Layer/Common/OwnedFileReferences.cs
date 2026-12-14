namespace Application_Layer.Common;

public sealed record ServiceImageOwner(
    Guid TenantId,
    Guid OrganizationId,
    Guid ServiceId);

public sealed record UserAvatarOwner(string UserId);

public sealed record OrganizationLogoOwner(Guid TenantId, Guid OrganizationId);

public static class OwnedFilePathPolicy
{
    public static string CreateServiceBlobName(
        ServiceImageOwner owner,
        Guid fileId,
        string extension)
    {
        EnsureValid(owner);
        if (fileId == Guid.Empty) throw new ArgumentException("File ID is required.", nameof(fileId));
        if (string.IsNullOrWhiteSpace(extension) || extension[0] != '.')
            throw new ArgumentException("A normalized file extension is required.", nameof(extension));

        return $"tenants/{owner.TenantId:N}/organizations/{owner.OrganizationId:N}/services/{owner.ServiceId:N}/images/{fileId:N}{extension}";
    }

    public static string CreateAvatarBlobName(UserAvatarOwner owner)
    {
        EnsureValid(owner);
        return $"avatars/{owner.UserId}";
    }

    public static string CreateOrganizationLogoBlobName(
        OrganizationLogoOwner owner,
        Guid fileId,
        string extension)
    {
        EnsureValid(owner);
        if (fileId == Guid.Empty) throw new ArgumentException("File ID is required.", nameof(fileId));
        if (string.IsNullOrWhiteSpace(extension) || extension[0] != '.')
            throw new ArgumentException("A normalized file extension is required.", nameof(extension));

        return $"tenants/{owner.TenantId:N}/organizations/{owner.OrganizationId:N}/branding/{fileId:N}{extension}";
    }

    public static void EnsureServiceReference(ServiceImageOwner owner, string blobPath)
    {
        EnsureValid(owner);
        var blobName = GetBlobName(blobPath);
        if (!blobName.StartsWith("tenants/", StringComparison.Ordinal))
        {
            // Legacy Elsa references predate owner-aware namespaces. Their authority
            // comes from the already scoped Service that supplied this reference.
            return;
        }

        var expectedPrefix =
            $"tenants/{owner.TenantId:N}/organizations/{owner.OrganizationId:N}/services/{owner.ServiceId:N}/images/";
        if (!blobName.StartsWith(expectedPrefix, StringComparison.Ordinal) ||
            blobName.Length == expectedPrefix.Length)
        {
            throw new UnauthorizedAccessException("The service image does not belong to the supplied owner.");
        }
    }

    public static void EnsureAvatarReference(UserAvatarOwner owner, string blobPath)
    {
        EnsureValid(owner);
        var blobName = GetBlobName(blobPath);
        if (!string.Equals(blobName, CreateAvatarBlobName(owner), StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("The avatar does not belong to the supplied user.");
        }
    }

    public static void EnsureOrganizationLogoReference(
        OrganizationLogoOwner owner,
        string blobPath)
    {
        EnsureValid(owner);
        var blobName = GetBlobName(blobPath);
        var expectedPrefix =
            $"tenants/{owner.TenantId:N}/organizations/{owner.OrganizationId:N}/branding/";
        if (!blobName.StartsWith(expectedPrefix, StringComparison.Ordinal) ||
            blobName.Length == expectedPrefix.Length)
        {
            throw new UnauthorizedAccessException("The logo does not belong to the supplied organization.");
        }
    }

    public static bool IsExternalUrl(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
         value.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    private static string GetBlobName(string blobPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blobPath);
        var separatorIndex = blobPath.IndexOf('/');
        if (separatorIndex <= 0 || separatorIndex == blobPath.Length - 1)
        {
            throw new InvalidOperationException("Blob path must be stored as '<container>/<blobName>'.");
        }

        return blobPath[(separatorIndex + 1)..];
    }

    private static void EnsureValid(ServiceImageOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (owner.TenantId == Guid.Empty || owner.OrganizationId == Guid.Empty || owner.ServiceId == Guid.Empty)
            throw new ArgumentException("Tenant, organization and service ownership are required.", nameof(owner));
    }

    private static void EnsureValid(UserAvatarOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner.UserId);
        if (owner.UserId.Contains('/') || owner.UserId.Contains('\\'))
            throw new ArgumentException("User ID cannot contain path separators.", nameof(owner));
    }

    private static void EnsureValid(OrganizationLogoOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (owner.TenantId == Guid.Empty || owner.OrganizationId == Guid.Empty)
            throw new ArgumentException("Tenant and organization ownership are required.", nameof(owner));
    }
}
