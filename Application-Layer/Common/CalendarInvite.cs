using System.Globalization;
using System.Text;
using Domain_Layer.Common;
using Domain_Layer.Models;

namespace Application_Layer.Common;

/// <summary>
/// Bygger en iCalendar-fil för en bokning. Kunden lägger tiden i sin egen
/// kalender och får därmed en påminnelse från sin telefon — oberoende av om
/// klinikens mejl eller notiser når fram. Filen innehåller bara det kunden
/// redan ser: behandling, tid, medarbetarens namn och plats.
/// </summary>
public static class CalendarInvite
{
    public const string ContentType = "text/calendar";

    public static string FileName(BookingModel booking) =>
        $"bokning-{booking.StartTime:yyyy-MM-dd-HHmm}.ics";

    public static string Build(
        BookingModel booking,
        string serviceName,
        string? employeeName,
        string brandName,
        string? locationDescription)
    {
        var description = employeeName is null
            ? $"{serviceName} hos {brandName}."
            : $"{serviceName} hos {employeeName}, {brandName}.";

        // Kalenderposten speglar bokningens status: en avbokad tid ska
        // försvinna ur kundens kalender när filen läses in på nytt.
        var cancelled = booking.Status == BookingStatus.Cancelled;

        var content = new StringBuilder();
        content.Append("BEGIN:VCALENDAR\r\n");
        content.Append("VERSION:2.0\r\n");
        content.Append("PRODID:-//Elsa Beauty//Bokning//SV\r\n");
        content.Append("CALSCALE:GREGORIAN\r\n");
        content.Append(cancelled ? "METHOD:CANCEL\r\n" : "METHOD:PUBLISH\r\n");
        content.Append("BEGIN:VEVENT\r\n");
        Append(content, "UID", $"{booking.Id}@elsabeauty");
        Append(content, "DTSTAMP", Utc(DateTime.UtcNow));
        Append(content, "DTSTART", Utc(SwedishTime.ToUtc(booking.StartTime)));
        Append(content, "DTEND", Utc(SwedishTime.ToUtc(booking.EndTime)));
        Append(content, "SUMMARY", $"{serviceName} — {brandName}");
        Append(content, "DESCRIPTION", description);
        if (!string.IsNullOrWhiteSpace(locationDescription))
        {
            Append(content, "LOCATION", locationDescription);
        }

        Append(content, "STATUS", cancelled ? "CANCELLED" : "CONFIRMED");
        content.Append("END:VEVENT\r\n");
        content.Append("END:VCALENDAR\r\n");
        return content.ToString();
    }

    private static string Utc(DateTime value) =>
        value.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// Skriver en rad med iCalendar-escaping och radbrytning vid 75 oktetter,
    /// annars förkastar strikta kalenderklienter filen.
    /// </summary>
    private static void Append(StringBuilder content, string name, string value)
    {
        var escaped = value
            .Replace("\\", "\\\\")
            .Replace(";", "\\;")
            .Replace(",", "\\,")
            .Replace("\r\n", "\\n")
            .Replace("\n", "\\n");

        var line = $"{name}:{escaped}";
        var bytes = Encoding.UTF8.GetByteCount(line);
        if (bytes <= 75)
        {
            content.Append(line).Append("\r\n");
            return;
        }

        var written = 0;
        foreach (var chunk in Fold(line))
        {
            content.Append(written == 0 ? chunk : " " + chunk).Append("\r\n");
            written++;
        }
    }

    private static IEnumerable<string> Fold(string line)
    {
        var chunk = new StringBuilder();
        var bytes = 0;
        foreach (var character in line)
        {
            var size = Encoding.UTF8.GetByteCount([character]);

            // Fortsättningsrader inleds med ett mellanslag, så de rymmer en oktett mindre.
            if (bytes + size > 74 && chunk.Length > 0)
            {
                yield return chunk.ToString();
                chunk.Clear();
                bytes = 0;
            }

            chunk.Append(character);
            bytes += size;
        }

        if (chunk.Length > 0)
        {
            yield return chunk.ToString();
        }
    }
}
