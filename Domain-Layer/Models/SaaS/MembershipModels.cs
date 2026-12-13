namespace Domain_Layer.Models.SaaS;

public sealed class TenantMembershipModel
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string UserId { get; set; } = string.Empty;
    public TenantMembershipRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }

    public TenantModel Tenant { get; set; } = null!;
}

public sealed class OrganizationMembershipModel
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrganizationId { get; set; }
    public string UserId { get; set; } = string.Empty;
    public OrganizationMembershipRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }

    public OrganizationModel Organization { get; set; } = null!;
}

public sealed class LocationMembershipModel
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid LocationId { get; set; }
    public string UserId { get; set; } = string.Empty;
    public LocationMembershipRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }

    public LocationModel Location { get; set; } = null!;
}

public enum TenantMembershipRole
{
    Owner,
    Administrator
}

public enum OrganizationMembershipRole
{
    Administrator
}

/// <summary>
/// Rollen lagras som text, så ordningen här bär ingen betydelse i databasen.
///
/// Här fanns tidigare Receptionist och Manager. Ingen av dem tilldelades av
/// någon kodväg — Manager sattes bara av seedern, till ett konto som redan var
/// klinikadministratör och därför inte behövde den. Båda gav ändå rättigheter i
/// behörighetsreglerna, vilket fick dem att läsas som krav.
///
/// Behörigheten att driva kliniken ligger på organisationen. Salongsnivån
/// svarar bara på var någon arbetar. Den dag en klinik med flera salonger
/// behöver en salongsansvarig byggs rollen mot det fallet, och definieras då av
/// det som faktiskt skiljer: att få lägga andras scheman och behörigheter på
/// sin egen salong.
/// </summary>
public enum LocationMembershipRole
{
    Employee
}
