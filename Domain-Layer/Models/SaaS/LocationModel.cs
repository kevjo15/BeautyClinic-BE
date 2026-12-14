namespace Domain_Layer.Models.SaaS;

public sealed class LocationModel
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string TimeZoneId { get; set; } = "Europe/Stockholm";
    public string? AddressLine1 { get; set; }
    public string? AddressLine2 { get; set; }
    public string? PostalCode { get; set; }
    public string? City { get; set; }
    public string? CountryCode { get; set; }
    public string? ContactEmail { get; set; }
    public string? ContactPhone { get; set; }
    public string? VisitInstructions { get; set; }
    public bool IsPublic { get; set; }
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }

    public TenantModel Tenant { get; set; } = null!;
    public OrganizationModel Organization { get; set; } = null!;
    public ICollection<LocationMembershipModel> Memberships { get; set; } = [];
}
