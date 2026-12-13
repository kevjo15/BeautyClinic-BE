using Application_Layer.Common;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Application_Layer.Queries.BookingQueries.GetBookingsReport;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using FakeItEasy;

namespace Test_Layer.BookingTests;

/// <summary>
/// ADR 0011 export/customer-data slice: CSV export is mandatory-gated (no audit
/// row → no file), the screen report and staff customer-history reads are
/// best-effort, and denied attempts become Denied events.
/// </summary>
[TestFixture]
public class ReportExportAuditTests
{
    private IBookingRepository _bookingRepository = null!;
    private IBookingAuthorizationService _authorization = null!;
    private IAuditEventWriter _audit = null!;
    private GetBookingsReportQueryHandler _reportHandler = null!;

    [SetUp]
    public void SetUp()
    {
        _bookingRepository = A.Fake<IBookingRepository>();
        _authorization = A.Fake<IBookingAuthorizationService>();
        _audit = A.Fake<IAuditEventWriter>();
        _reportHandler = new GetBookingsReportQueryHandler(_bookingRepository, _authorization, _audit);

        A.CallTo(() => _bookingRepository.GetByDateRangeAsync(A<DateTime>._, A<DateTime>._, A<bool>._))
            .Returns(
            [
                new BookingModel
                {
                    Id = Guid.NewGuid(),
                    StartTime = new DateTime(2026, 7, 1, 10, 0, 0),
                    EndTime = new DateTime(2026, 7, 1, 10, 30, 0),
                    Service = new ServiceModel { Name = "Botox Panna", Price = 2000m },
                    User = new UserModel { FirstName = "Karin", LastName = "Karlsson" },
                },
            ]);
    }

    [Test]
    public async Task Report_csv_export_writes_mandatory_audit_before_file_result()
    {
        AuditEventDraft? required = null;
        A.CallTo(() => _audit.AppendRequiredAsync(A<AuditEventDraft>._, A<CancellationToken>._))
            .Invokes((AuditEventDraft draft, CancellationToken _) => required = draft);

        var report = await _reportHandler.Handle(
            new GetBookingsReportQuery(new DateTime(2026, 7, 1), new DateTime(2026, 7, 7), ForExport: true),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(report.Rows, Has.Count.EqualTo(1));
            Assert.That(required, Is.Not.Null, "exporten måste skriva en obligatorisk auditrad");
            Assert.That(required!.Action, Is.EqualTo(AuditActions.ReportExported));
            Assert.That(required.TargetType, Is.EqualTo(AuditTargetTypes.BookingsReport));
            Assert.That(required.TargetId, Is.EqualTo("2026-07-01..2026-07-07"));
            Assert.That(required.Outcome, Is.EqualTo(AuditOutcome.Success));
            Assert.That(required.Metadata, Does.Contain("\"rowCount\":1"));
        });
        A.CallTo(() => _audit.AppendBestEffortAsync(A<AuditEventDraft>._, A<CancellationToken>._))
            .MustNotHaveHappened();

        // Kan auditraden inte skrivas serveras ingen fil — felet måste bubbla.
        A.CallTo(() => _audit.AppendRequiredAsync(A<AuditEventDraft>._, A<CancellationToken>._))
            .Throws(new InvalidOperationException("audit insert failed"));

        Assert.ThrowsAsync<InvalidOperationException>(() => _reportHandler.Handle(
            new GetBookingsReportQuery(new DateTime(2026, 7, 1), new DateTime(2026, 7, 7), ForExport: true),
            CancellationToken.None));
    }

    [Test]
    public async Task Screen_report_view_is_audited_best_effort_not_gated()
    {
        var report = await _reportHandler.Handle(
            new GetBookingsReportQuery(new DateTime(2026, 7, 1), new DateTime(2026, 7, 7)),
            CancellationToken.None);

        Assert.That(report.Rows, Has.Count.EqualTo(1));
        A.CallTo(() => _audit.AppendBestEffortAsync(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.ReportGenerated &&
                    draft.Outcome == AuditOutcome.Success),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _audit.AppendRequiredAsync(A<AuditEventDraft>._, A<CancellationToken>._))
            .MustNotHaveHappened();
    }

    [Test]
    public void Report_csv_denied_without_membership_writes_denied_audit()
    {
        A.CallTo(() => _authorization.EnsureCanManageBookings())
            .Throws(new BusinessAccessDeniedException("no membership"));

        Assert.ThrowsAsync<BusinessAccessDeniedException>(() => _reportHandler.Handle(
            new GetBookingsReportQuery(new DateTime(2026, 7, 1), new DateTime(2026, 7, 7), ForExport: true),
            CancellationToken.None));

        A.CallTo(() => _audit.AppendBestEffortAsync(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.ReportExported &&
                    draft.Outcome == AuditOutcome.Denied),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _bookingRepository.GetByDateRangeAsync(A<DateTime>._, A<DateTime>._, A<bool>._))
            .MustNotHaveHappened();
    }

    [Test]
    public async Task Staff_customer_history_read_writes_best_effort_audit_with_customer_target()
    {
        var mapper = A.Fake<IApplicationMapper>();
        var handler = new GetBookingsByUserIdQueryHandler(
            _bookingRepository, mapper, _authorization, _audit);
        A.CallTo(() => _bookingRepository.GetByUserIdAsync("customer-1"))
            .Returns([new BookingModel { Id = Guid.NewGuid(), UserId = "customer-1" }]);

        await handler.Handle(
            new GetBookingsByUserIdQuery("customer-1", requireManagementAccess: true),
            CancellationToken.None);

        A.CallTo(() => _audit.AppendBestEffortAsync(
                A<AuditEventDraft>.That.Matches(draft =>
                    draft.Action == AuditActions.CustomerBookingsViewed &&
                    draft.TargetType == AuditTargetTypes.CustomerBookings &&
                    draft.TargetId == "customer-1" &&
                    draft.Outcome == AuditOutcome.Success),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();

        // Kundens egen läsning är ingen känslig tredjepartsåtkomst och auditeras inte.
        Fake.ClearRecordedCalls(_audit);
        await handler.Handle(
            new GetBookingsByUserIdQuery("customer-1", requireManagementAccess: false),
            CancellationToken.None);
        A.CallTo(_audit).MustNotHaveHappened();
    }
}
