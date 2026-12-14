namespace Application_Layer.Common;

/// <summary>
/// Hur länge en auditrad sparas.
///
/// <para><b>Detta är ett förslag, inte ett fattat beslut.</b> ADR 0011 lämnade
/// perioden öppen i väntan på kvalificerad juridisk och redovisningsmässig
/// granskning. Värdena nedan är valda för att vara försvarbara i väntan på den,
/// och ändras på ett ställe.</para>
///
/// <para>Skälet till att perioden skiljer sig åt: GDPR kräver att
/// personuppgifter inte sparas längre än nödvändigt, medan bokföringslagen
/// kräver att räkenskapsinformation sparas i sju år. En enda period skulle
/// därför antingen radera för tidigt eller spara för länge. Raderna innehåller
/// id:n, aldrig namn eller kontaktuppgifter.</para>
/// </summary>
public static class AuditRetentionPolicy
{
    /// <summary>
    /// Händelser kring pengar. Sju år för att ligga i linje med
    /// bokföringslagens arkiveringstid — den auktoritativa räkenskapsinformationen
    /// finns hos Stripe och i klinikens bokföring, men de här raderna är
    /// bevisning om vad systemet gjorde och när.
    /// </summary>
    public static readonly TimeSpan Financial = TimeSpan.FromDays(365 * 7);

    /// <summary>
    /// Vem som fick åtkomst, vem som nekades, och vem som tittade på kunddata.
    /// Två år: långt nog att utreda en tvist eller ett intrång som upptäcks sent,
    /// kort nog att inte vara ett arkiv över personalens arbetsdagar.
    /// </summary>
    public static readonly TimeSpan AccessAndDataAccess = TimeSpan.FromDays(365 * 2);

    /// <summary>
    /// Vardagliga ändringar: bokningar, scheman, behörigheter att utföra
    /// behandlingar, klinikens egna uppgifter. Ett år täcker en full säsong och
    /// de reklamationer som faktiskt kommer.
    /// </summary>
    public static readonly TimeSpan Operational = TimeSpan.FromDays(365);

    private static readonly HashSet<string> FinancialActions = new(StringComparer.Ordinal)
    {
        AuditActions.BookingMarkedNoShow,
        AuditActions.BookingPaymentAutoRefunded,
        AuditActions.MerchantAccountConnected,
        AuditActions.MerchantAccountStatusChanged,
    };

    private static readonly HashSet<string> AccessActions = new(StringComparer.Ordinal)
    {
        AuditActions.GuestSessionStarted,
        AuditActions.GuestSessionVerified,
        AuditActions.GuestVerificationFailed,
        AuditActions.BookingManagementGrantIssued,
        AuditActions.BookingManagementAccessDenied,
        AuditActions.LocationMembershipGranted,
        AuditActions.LocationMembershipRevoked,
        AuditActions.StaffAccessProvisioned,
        AuditActions.AccountAnonymized,
        AuditActions.ReportGenerated,
        AuditActions.ReportExported,
        AuditActions.CustomerBookingsViewed,
        AuditActions.CustomerRecordsSearched,
        AuditActions.CustomerRecordLinked,
        AuditActions.AuditLogRead,
    };

    /// <summary>
    /// Perioden för en händelse. Okända handlingar behandlas som åtkomst — den
    /// längre av de två icke-finansiella perioderna, så en ny handling som
    /// glöms här sparas för länge snarare än raderas för tidigt.
    /// </summary>
    public static TimeSpan For(string action)
    {
        if (FinancialActions.Contains(action))
        {
            return Financial;
        }

        if (AccessActions.Contains(action))
        {
            return AccessAndDataAccess;
        }

        return OperationalActions.Contains(action) ? Operational : AccessAndDataAccess;
    }

    private static readonly HashSet<string> OperationalActions = new(StringComparer.Ordinal)
    {
        AuditActions.BookingCreated,
        AuditActions.BookingUpdated,
        AuditActions.BookingEmployeeAssigned,
        AuditActions.BookingCancelled,
        AuditActions.BookingWorkflowStatusChanged,
        AuditActions.CustomerRecordCreated,
        AuditActions.ScheduleSet,
        AuditActions.WorkDaysSet,
        AuditActions.WorkDaysGenerated,
        AuditActions.EligibilityGranted,
        AuditActions.EligibilityRevoked,
        AuditActions.AbsenceSet,
        AuditActions.AbsenceRemoved,
        AuditActions.LocationCreated,
        AuditActions.LocationUpdated,
        AuditActions.OrganizationProfileUpdated,
        AuditActions.OrganizationLogoUpdated,
    };

    /// <summary>Den längsta perioden. Ingen rad är äldre än så när gallringen kört.</summary>
    public static TimeSpan Longest => Financial;

    public static string[] FinancialActionNames => FinancialActions.ToArray();
    public static string[] OperationalActionNames => OperationalActions.ToArray();
}
