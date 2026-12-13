using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Queries.GuestBookingQueries.GetManagedBookingCalendar;

/// <summary>Kalenderfil för den token-bundna bokningen.</summary>
public sealed record GetManagedBookingCalendarQuery(string Token)
    : IRequest<OperationResult<CalendarFile>>;

public sealed record CalendarFile(string FileName, string Content);
