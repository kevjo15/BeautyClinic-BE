using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Queries.BookingQueries.GetBookingsReport
{
    public class GetBookingsReportQueryHandler : IRequestHandler<GetBookingsReportQuery, BookingsReportDTO>
    {
        private readonly IBookingRepository _bookingRepository;
        private readonly IBookingAuthorizationService _authorization;
        private readonly IAuditEventWriter _audit;

        public GetBookingsReportQueryHandler(
            IBookingRepository bookingRepository,
            IBookingAuthorizationService authorization,
            IAuditEventWriter audit)
        {
            _bookingRepository = bookingRepository;
            _authorization = authorization;
            _audit = audit;
        }

        public async Task<BookingsReportDTO> Handle(GetBookingsReportQuery request, CancellationToken cancellationToken)
        {
            var action = request.ForExport ? AuditActions.ReportExported : AuditActions.ReportGenerated;
            var targetId = $"{request.From:yyyy-MM-dd}..{request.To:yyyy-MM-dd}";
            try
            {
                _authorization.EnsureCanManageBookings();
            }
            catch (BusinessAccessDeniedException)
            {
                await _audit.AppendBestEffortAsync(new AuditEventDraft(
                    action,
                    AuditTargetTypes.BookingsReport,
                    targetId,
                    AuditOutcome.Denied,
                    IncludeLocation: true), cancellationToken);
                throw;
            }

            var from = request.From.Date;
            var toExclusive = request.To.Date.AddDays(1);

            // Ta med avbokade (soft-deletade) rader så rapporten kan visa dem.
            var bookings = await _bookingRepository.GetByDateRangeAsync(from, toExclusive, includeCancelled: true);

            var rows = bookings
                .OrderBy(b => b.StartTime)
                .Select(b => new BookingsReportRowDTO
                {
                    StartTime = b.StartTime,
                    ServiceName = b.Service?.Name ?? "Okänd behandling",
                    Price = b.Service?.Price ?? 0m,
                    CustomerName = b.CustomerRecord is { } customer
                        ? FormatName(customer.FirstName, customer.LastName)
                        : FormatName(b.User?.FirstName, b.User?.LastName),
                    EmployeeName = FormatName(b.Employee?.FirstName, b.Employee?.LastName),
                    IsCancelled = b.Status == BookingStatus.Cancelled,
                    IsNoShow = b.Status == BookingStatus.NoShow,
                })
                .ToList();

            // Omsättning och antal räknas bara på aktiva bokningar — avbokade och
            // uteblivna gav ingen behandlingsintäkt och ska inte blåsa upp siffrorna.
            // (No-show-avgiften bokförs hos Stripe och ingår inte här.)
            var activeRows = rows.Where(r => !r.IsCancelled && !r.IsNoShow).ToList();

            var perService = activeRows
                .GroupBy(r => r.ServiceName)
                .Select(g => new BookingsReportServiceLineDTO
                {
                    ServiceName = g.Key,
                    Count = g.Count(),
                    Revenue = g.Sum(r => r.Price),
                })
                .OrderByDescending(l => l.Revenue)
                .ToList();

            var report = new BookingsReportDTO
            {
                From = from,
                To = request.To.Date,
                TotalBookings = activeRows.Count,
                TotalRevenue = activeRows.Sum(r => r.Price),
                // Faktiskt inbetalt online (hela priset), återbetalt exkluderas.
                AmountCollected = bookings
                    .Where(b => b.PaymentStatus == PaymentStatus.PaidInFull)
                    .Sum(b => b.AmountPaid),
                CancelledBookings = rows.Count(r => r.IsCancelled),
                NoShowBookings = rows.Count(r => r.IsNoShow),
                PerService = perService,
                Rows = rows,
            };

            var draft = new AuditEventDraft(
                action,
                AuditTargetTypes.BookingsReport,
                targetId,
                AuditOutcome.Success,
                AuditMetadata.Report(from, request.To.Date, rows.Count),
                IncludeLocation: true);

            if (request.ForExport)
            {
                // Export är obligatorisk-gated: kan raden inte skrivas serveras ingen fil.
                await _audit.AppendRequiredAsync(draft, cancellationToken);
            }
            else
            {
                await _audit.AppendBestEffortAsync(draft, cancellationToken);
            }

            return report;
        }

        private static string FormatName(string? firstName, string? lastName)
        {
            var name = $"{firstName} {lastName}".Trim();
            return string.IsNullOrWhiteSpace(name) ? "–" : name;
        }
    }
}
