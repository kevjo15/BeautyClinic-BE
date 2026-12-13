namespace Domain_Layer.Models.SaaS;

public sealed class OrganizationModel
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string? LogoPath { get; set; }
    public string PrimaryColor { get; set; } = "#8E3F58";
    public string AccentColor { get; set; } = "#C25E76";
    public string? ContactEmail { get; set; }
    public string? ContactPhone { get; set; }
    public string? WebsiteUrl { get; set; }
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }

    public TenantModel Tenant { get; set; } = null!;
    public ICollection<LocationModel> Locations { get; set; } = [];
    public ICollection<OrganizationMembershipModel> Memberships { get; set; } = [];
}
