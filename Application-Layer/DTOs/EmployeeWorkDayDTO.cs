namespace Application_Layer.DTOs;

public class EmployeeWorkDayDTO
{
    public string Date { get; set; } = string.Empty;      // "yyyy-MM-dd"
    public string StartTime { get; set; } = string.Empty; // "HH:mm:ss" or "HH:mm"
    public string EndTime { get; set; } = string.Empty;   // "HH:mm:ss" or "HH:mm"

    // ADR 0014: valfri rast; utelämnad/null = ingen rast (bakåtkompatibelt).
    public string? BreakStart { get; set; }               // "HH:mm:ss" or "HH:mm"
    public string? BreakEnd { get; set; }                 // "HH:mm:ss" or "HH:mm"
}

/// <summary>
/// En schemalagd dag som den visas för den som schemalägger. Bär salongen dagen
/// ligger på — skrivvägen (<see cref="SetWorkDaysDTO"/>) gör det inte, eftersom
/// klienten aldrig får peka ut vilken salong en dag hör till. Den avgörs av
/// vilken salong man arbetar i.
/// </summary>
public class ScheduledWorkDayDTO
{
    public string Date { get; set; } = string.Empty;      // "yyyy-MM-dd"
    public string StartTime { get; set; } = string.Empty; // "HH:mm:ss"
    public string EndTime { get; set; } = string.Empty;   // "HH:mm:ss"
    public string? BreakStart { get; set; }
    public string? BreakEnd { get; set; }
    public string LocationName { get; set; } = string.Empty;

    /// <summary>Om dagen ligger på salongen man arbetar i just nu.</summary>
    public bool IsAtCurrentLocation { get; set; }
}

public class SetWorkDaysDTO
{
    public string From { get; set; } = string.Empty; // "yyyy-MM-dd" start of range
    public string To { get; set; } = string.Empty;   // "yyyy-MM-dd" end of range
    public List<EmployeeWorkDayDTO> WorkDays { get; set; } = new();
}

public class GenerateWorkDaysDTO
{
    public string From { get; set; } = string.Empty; // "yyyy-MM-dd"
    public string To { get; set; } = string.Empty;   // "yyyy-MM-dd"
}
