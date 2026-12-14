using System.Text.Json;
using Domain_Layer.Models.SaaS;

namespace Application_Layer.Common;

/// <summary>
/// Server-derived audit actor (ADR 0011). Background work never manufactures
/// a user ID: system execution is recorded as System with a null ID and
/// verified external callers as Integration with a stable integration name.
/// </summary>
public sealed record AuditActor(AuditActorType Type, string? Id)
{
    public static readonly AuditActor System = new(AuditActorType.System, null);

    public static AuditActor ForUser(string userId) => new(AuditActorType.User, userId);

    public static AuditActor ForIntegration(string integrationName) =>
        new(AuditActorType.Integration, integrationName);
}

public static class AuditActions
{
    public const string BookingCreated = "booking.created";
    public const string BookingUpdated = "booking.updated";
    public const string BookingEmployeeAssigned = "booking.employee_assigned";
    public const string BookingCancelled = "booking.cancelled";
    public const string BookingMarkedNoShow = "booking.marked_no_show";
    public const string BookingWorkflowStatusChanged = "booking.workflow_status_changed";
    public const string CustomerRecordCreated = "customer_record.created";
    public const string CustomerRecordsSearched = "customer_records.searched";
    public const string CustomerRecordLinked = "customer_record.linked";
    public const string GuestSessionStarted = "guest_booking.session_started";
    public const string GuestSessionVerified = "guest_booking.session_verified";
    public const string GuestVerificationFailed = "guest_booking.verification_failed";
    public const string BookingManagementGrantIssued = "booking_management_grant.issued";
    public const string BookingManagementAccessDenied = "booking_management.access_denied";
    public const string BookingPaymentAutoRefunded = "booking.payment_auto_refunded";
    public const string ReportGenerated = "report.generated";
    public const string ReportExported = "report.exported";
    public const string CustomerBookingsViewed = "customer_bookings.viewed";
    public const string AccountAnonymized = "account.anonymized";
    public const string ScheduleSet = "schedule.set";
    public const string WorkDaysSet = "workdays.set";
    public const string WorkDaysGenerated = "workdays.generated";
    public const string EligibilityGranted = "eligibility.granted";
    public const string EligibilityRevoked = "eligibility.revoked";
    public const string AbsenceSet = "absence.set";
    public const string AbsenceRemoved = "absence.removed";
    public const string LocationCreated = "location.created";
    public const string LocationUpdated = "location.updated";
    public const string OrganizationProfileUpdated = "organization.profile_updated";
    public const string OrganizationLogoUpdated = "organization.logo_updated";
    public const string MerchantAccountConnected = "merchant_account.connected";
    public const string MerchantAccountStatusChanged = "merchant_account.status_changed";
    public const string LocationMembershipGranted = "location_membership.granted";
    public const string LocationMembershipRevoked = "location_membership.revoked";
    public const string StaffAccessProvisioned = "staff.access_provisioned";

    /// <summary>Någon läste auditloggen. Att läsa bevisningen är i sig känsligt.</summary>
    public const string AuditLogRead = "audit_log.read";

    /// <summary>Gallringen tog bort utgångna rader. Vad som togs bort ska synas.</summary>
    public const string AuditLogPurged = "audit_log.purged";
}

public static class AuditTargetTypes
{
    public const string Booking = "Booking";
    public const string PaymentIntent = "PaymentIntent";
    public const string BookingsReport = "BookingsReport";
    public const string CustomerBookings = "CustomerBookings";
    public const string CustomerRecord = "CustomerRecord";
    public const string GuestBookingSession = "GuestBookingSession";
    public const string BookingManagementGrant = "BookingManagementGrant";
    public const string ApplicationUser = "ApplicationUser";
    public const string EmployeeSchedule = "EmployeeSchedule";
    public const string EmployeeServiceEligibility = "EmployeeServiceEligibility";
    public const string EmployeeAbsence = "EmployeeAbsence";
    public const string Location = "Location";
    public const string Organization = "Organization";
    public const string MerchantAccount = "MerchantAccount";
    public const string LocationMembership = "LocationMembership";
    public const string AuditLog = "AuditLog";
}

public static class AuditIntegrations
{
    public const string StripeWebhook = "stripe-webhook";
}

/// <summary>
/// Whitelist-by-construction metadata: only these compile-time-known records
/// can be serialized into an audit row. Card data, tokens, names, emails and
/// free text are structurally impossible here — do not add such fields.
/// </summary>
public static class AuditMetadata
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    private sealed record AssignmentMetadata(string? PreviousEmployeeId, string NewEmployeeId);

    private sealed record CancellationMetadata(bool Refunded, bool PaidOnline, string? RefundIdempotencyKey);

    private sealed record NoShowMetadata(bool FeeCharged, long? AmountMinorUnit, string? Currency, string? IdempotencyKey);

    private sealed record CreationMetadata(bool PaidOnline, string? PaymentIntentRef);

    private sealed record WorkflowStatusMetadata(string PreviousStatus, string NewStatus);

    private sealed record StaffBookingMetadata(string Source);

    private sealed record SearchResultMetadata(int ResultCount);

    private sealed record AutoRefundMetadata(string Reason, string IdempotencyKey);

    private sealed record ReportMetadata(string FromDate, string ToDate, int RowCount);

    private sealed record CustomerBookingsMetadata(int BookingCount);

    private sealed record ScheduleMetadata(int DayCount);

    private sealed record WorkDaysMetadata(string FromDate, string ToDate, int WorkDayCount);

    private sealed record EligibilityMetadata(Guid ServiceId);

    private sealed record AbsenceMetadata(string FromDate, string ToDate);

    private sealed record LocationMembershipMetadata(Guid LocationId);

    /// <summary>Vilken behörighet en inbjudan delade ut, och var. Inga namn.</summary>
    private sealed record StaffInvitationMetadata(Guid LocationId, string Role);

    private sealed record GuestSessionMetadata(Guid ServiceId, bool PhoneProvided);

    private sealed record GuestVerificationMetadata(int AttemptCount, bool Locked);

    private sealed record GuestBookingMetadata(bool ReusedCustomerRecord, bool AmbiguousContactMatch);

    private sealed record MerchantStatusMetadata(bool ChargesEnabled, bool PayoutsEnabled, bool DetailsSubmitted);

    public static string Assignment(string? previousEmployeeId, string newEmployeeId) =>
        JsonSerializer.Serialize(new AssignmentMetadata(previousEmployeeId, newEmployeeId), Options);

    public static string Cancellation(bool refunded, bool paidOnline, string? refundIdempotencyKey) =>
        JsonSerializer.Serialize(new CancellationMetadata(refunded, paidOnline, refundIdempotencyKey), Options);

    public static string NoShow(bool feeCharged, long? amountMinorUnit, string? currency, string? idempotencyKey) =>
        JsonSerializer.Serialize(new NoShowMetadata(feeCharged, amountMinorUnit, currency, idempotencyKey), Options);

    public static string Creation(bool paidOnline, string? paymentIntentRef) =>
        JsonSerializer.Serialize(new CreationMetadata(paidOnline, paymentIntentRef), Options);

    public static string WorkflowStatus(string previousStatus, string newStatus) =>
        JsonSerializer.Serialize(new WorkflowStatusMetadata(previousStatus, newStatus), Options);

    public static string StaffBooking(string source) =>
        JsonSerializer.Serialize(new StaffBookingMetadata(source), Options);

    private sealed record AuditLogReadMetadata(int Page, int PageSize, string? ActionFilter);

    private sealed record AuditLogPurgeMetadata(int RemovedTotal, int DistinctActions);

    /// <summary>
    /// Vad någon bad om när hon läste loggen. Filtret räknas som avsikt, inte
    /// som data — det avslöjar ingenting om kunder.
    /// </summary>
    public static string AuditLogRead(int page, int pageSize, string? actionFilter) =>
        JsonSerializer.Serialize(new AuditLogReadMetadata(page, pageSize, actionFilter), Options);

    /// <summary>
    /// Hur mycket gallringen tog bort. Antal, aldrig vilka rader — de är borta
    /// och ska inte lämna ett eko av sitt innehåll.
    /// </summary>
    public static string AuditLogPurge(int removedTotal, int distinctActions) =>
        JsonSerializer.Serialize(new AuditLogPurgeMetadata(removedTotal, distinctActions), Options);

    public static string SearchResults(int resultCount) =>
        JsonSerializer.Serialize(new SearchResultMetadata(resultCount), Options);

    public static string AutoRefund(string reason, string idempotencyKey) =>
        JsonSerializer.Serialize(new AutoRefundMetadata(reason, idempotencyKey), Options);

    public static string Report(DateTime fromDate, DateTime toDate, int rowCount) =>
        JsonSerializer.Serialize(new ReportMetadata(
            fromDate.ToString("yyyy-MM-dd"), toDate.ToString("yyyy-MM-dd"), rowCount), Options);

    public static string CustomerBookings(int bookingCount) =>
        JsonSerializer.Serialize(new CustomerBookingsMetadata(bookingCount), Options);

    public static string Schedule(int dayCount) =>
        JsonSerializer.Serialize(new ScheduleMetadata(dayCount), Options);

    public static string WorkDays(DateOnly fromDate, DateOnly toDate, int workDayCount) =>
        JsonSerializer.Serialize(new WorkDaysMetadata(
            fromDate.ToString("yyyy-MM-dd"), toDate.ToString("yyyy-MM-dd"), workDayCount), Options);

    public static string Eligibility(Guid serviceId) =>
        JsonSerializer.Serialize(new EligibilityMetadata(serviceId), Options);

    // Bara perioden — frånvaro har ingen orsak att logga (ADR 0013).
    public static string Absence(DateOnly fromDate, DateOnly toDate) =>
        JsonSerializer.Serialize(new AbsenceMetadata(
            fromDate.ToString("yyyy-MM-dd"), toDate.ToString("yyyy-MM-dd")), Options);

    public static string LocationMembership(Guid locationId) =>
        JsonSerializer.Serialize(new LocationMembershipMetadata(locationId), Options);

    public static string StaffInvitation(Guid locationId, string role) =>
        JsonSerializer.Serialize(new StaffInvitationMetadata(locationId, role), Options);

    // ADR 0022: gästspåret får bära vald behandling och strukturella flaggor —
    // aldrig namn, e-post, telefon, engångskod eller hanteringstoken.
    public static string GuestSession(Guid serviceId, bool phoneProvided) =>
        JsonSerializer.Serialize(new GuestSessionMetadata(serviceId, phoneProvided), Options);

    public static string GuestVerification(int attemptCount, bool locked) =>
        JsonSerializer.Serialize(new GuestVerificationMetadata(attemptCount, locked), Options);

    public static string GuestBooking(bool reusedCustomerRecord, bool ambiguousContactMatch) =>
        JsonSerializer.Serialize(new GuestBookingMetadata(reusedCustomerRecord, ambiguousContactMatch), Options);

    // ADR 0005: bara Stripes verdikt. Aldrig bankuppgifter eller ägaruppgifter —
    // dem tar vi aldrig emot, och de får inte finnas i vårt auditspår.
    public static string MerchantStatus(bool chargesEnabled, bool payoutsEnabled, bool detailsSubmitted) =>
        JsonSerializer.Serialize(
            new MerchantStatusMetadata(chargesEnabled, payoutsEnabled, detailsSubmitted), Options);
}
