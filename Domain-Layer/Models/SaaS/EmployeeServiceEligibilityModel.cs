namespace Domain_Layer.Models.SaaS;

/// <summary>
/// Location-scopad koppling: denna anställda får bokas för denna behandling på
/// denna filial (ADR 0012). Bokningsbarhet är ett bemanningsbeslut per filial,
/// inte enbart ett kompetenspåstående — därför Location-scope, inte Organization.
/// </summary>
public sealed class EmployeeServiceEligibilityModel
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid LocationId { get; set; }
    public string EmployeeId { get; set; } = string.Empty;
    public Guid ServiceId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
}
