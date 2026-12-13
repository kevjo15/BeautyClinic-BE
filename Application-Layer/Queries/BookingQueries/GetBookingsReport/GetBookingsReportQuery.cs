using Application_Layer.DTOs;
using MediatR;

namespace Application_Layer.Queries.BookingQueries.GetBookingsReport
{
    /// <summary>
    /// Bokningsrapport för adminvyn. From/To är inklusiva datum. ForExport skiljer
    /// nedladdning (CSV — obligatorisk audit-gating, ADR 0011) från skärmvyn.
    /// </summary>
    public record GetBookingsReportQuery(DateTime From, DateTime To, bool ForExport = false)
        : IRequest<BookingsReportDTO>;
}
