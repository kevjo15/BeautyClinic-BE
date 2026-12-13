namespace Domain_Layer.Models
{
    public class EmployeeScheduleModel
    {
        public Guid Id { get; set; }
        public Guid TenantId { get; set; }
        public Guid OrganizationId { get; set; }
        public Guid LocationId { get; set; }
        public string EmployeeId { get; set; } = string.Empty;
        public DayOfWeek DayOfWeek { get; set; }
        public TimeSpan StartTime { get; set; }
        public TimeSpan EndTime { get; set; }

        // ADR 0014: en valfri rast per dag; NULL = ingen rast.
        public TimeSpan? BreakStart { get; set; }
        public TimeSpan? BreakEnd { get; set; }
    }
}
