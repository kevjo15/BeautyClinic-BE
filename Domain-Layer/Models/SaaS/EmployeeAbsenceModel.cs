namespace Domain_Layer.Models.SaaS;

/// <summary>
/// Heldagsfrånvaro (ADR 0013). Medvetet UTAN orsaksfält — sjukfrånvaro är
/// hälsonära data och bokningsflödet behöver bara veta ATT personen är borta,
/// aldrig varför. Kategori/orsak är TBD ägare + juridisk granskning.
/// </summary>
public sealed class EmployeeAbsenceModel
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid LocationId { get; set; }
    public string EmployeeId { get; set; } = string.Empty;
    public DateOnly FromDate { get; set; }
    public DateOnly ToDate { get; set; }
    public DateTime CreatedAt { get; set; }
}
