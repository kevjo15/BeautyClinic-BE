namespace Domain_Layer.Models.SaaS;

public sealed class TenantModel
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }

    public ICollection<OrganizationModel> Organizations { get; set; } = [];
    public ICollection<TenantMembershipModel> Memberships { get; set; } = [];
}
