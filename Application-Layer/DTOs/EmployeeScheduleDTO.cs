namespace Application_Layer.DTOs
{
    public class EmployeeScheduleDTO
    {
        public DayOfWeek DayOfWeek { get; set; }
        public TimeSpan StartTime { get; set; }
        public TimeSpan EndTime { get; set; }

        // ADR 0014: valfri rast; utelämnad = ingen rast (bakåtkompatibelt).
        public TimeSpan? BreakStart { get; set; }
        public TimeSpan? BreakEnd { get; set; }
    }
}
