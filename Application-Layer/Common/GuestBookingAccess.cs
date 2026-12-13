using Application_Layer.Interfaces;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;

namespace Application_Layer.Common;

/// <summary>
/// ADR 0022: gemensam tokenkontroll för publik läsning och avbokning. Okänd,
/// återkallad och utgången token ger samma svar och samma audit-spår, så
/// länken går inte att prova sig fram till.
/// </summary>
public static class GuestBookingAccess
{
    public const string DeniedMessage =
        "Länken är inte längre giltig. Kontakta kliniken om du behöver hjälp.";

    public static async Task<(BookingManagementGrantModel Grant, BookingModel Booking)?> ResolveAsync(
        string? token,
        IBookingManagementGrantRepository grants,
        IGuestSecretProtector secrets,
        IAuditEventWriter audit,
        CancellationToken cancellationToken)
    {
        var candidate = (token ?? string.Empty).Trim();
        if (candidate.Length > 0)
        {
            var access = await grants.FindActiveByTokenHashAsync(
                secrets.Hash(candidate), DateTime.UtcNow);
            if (access is not null)
            {
                return access;
            }
        }

        // Det finns inget giltigt mål att peka ut, och hashen får aldrig
        // auditeras — därför en konstant TargetId.
        await audit.AppendBestEffortAsync(new AuditEventDraft(
            AuditActions.BookingManagementAccessDenied,
            AuditTargetTypes.BookingManagementGrant,
            "unresolved",
            AuditOutcome.Denied,
            IncludeLocation: true), cancellationToken);
        return null;
    }
}
