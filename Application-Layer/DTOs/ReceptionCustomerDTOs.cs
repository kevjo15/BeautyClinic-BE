namespace Application_Layer.DTOs;

public sealed class ReceptionCustomerDTO
{
    public Guid Id { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? PhoneNumber { get; set; }
    public bool HasLinkedAccount { get; set; }
}

public sealed class CreateReceptionCustomerDTO
{
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string? PhoneNumber { get; set; }
}

public sealed class CreateReceptionBookingDTO
{
    public Guid CustomerRecordId { get; set; }
    public Guid ServiceId { get; set; }
    public string EmployeeId { get; set; } = string.Empty;
    public DateTime StartTime { get; set; }
    public string Source { get; set; } = "StaffAssisted";
}
