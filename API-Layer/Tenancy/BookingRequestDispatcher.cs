using Application_Layer.Commands.BookingCommands.CancelBooking;
using Application_Layer.Commands.BookingCommands.UpdateBooking;
using Application_Layer.Commands.GuestBookingCommands.CancelManagedBooking;
using Application_Layer.Commands.GuestBookingCommands.RescheduleManagedBooking;
using Application_Layer.Common;
using Application_Layer.Interfaces;
using Application_Layer.Queries.BookingQueries.GetBookingById;
using Application_Layer.Queries.GuestBookingQueries.GetManagedBooking;
using Application_Layer.Queries.GuestBookingQueries.GetManagedBookingAvailability;
using Application_Layer.Queries.GuestBookingQueries.GetManagedBookingCalendar;
using Domain_Layer.Models;
using MediatR;

namespace API_Layer.Tenancy;

/// <summary>
/// Location changes come only from an owned booking, a validated grant or a
/// verified payment. Public headers and route values never establish ownership.
/// </summary>
public sealed class BookingRequestDispatcher(
    IMediator mediator, IBusinessScopeAccessor scopeAccessor,
    IServiceScopeFactory scopeFactory, IServiceProvider services,
    IBookingRepository bookings) : IBusinessScopeDispatcher
{
    public async Task<T> SendAsync<T>(IRequest<T> request, CancellationToken cancellationToken = default)
    {
        BookingModel? booking = null;
        var token = request switch
        {
            GetManagedBookingQuery query => query.Token,
            GetManagedBookingAvailabilityQuery query => query.Token,
            GetManagedBookingCalendarQuery query => query.Token,
            CancelManagedBookingCommand command => command.Token,
            RescheduleManagedBookingCommand command => command.Token,
            _ => null
        };
        if (!string.IsNullOrWhiteSpace(token))
        {
            var secrets = services.GetRequiredService<IGuestSecretProtector>();
            var grants = services.GetRequiredService<IBookingManagementGrantRepository>();
            var access = await grants.FindActiveByTokenHashAsync(secrets.Hash(token.Trim()), DateTime.UtcNow);
            booking = access?.Booking;
        }
        else
        {
            var owner = request switch
            {
                GetBookingByIdQuery query => (query.Id, query.RequestingUserId),
                UpdateBookingCommand command => (command.Id, command.RequestingUserId),
                CancelBookingCommand command => (command.Id, command.RequestingUserId),
                _ => (Guid.Empty, null)
            };
            if (owner.Item1 != Guid.Empty && !string.IsNullOrWhiteSpace(owner.Item2))
                booking = await bookings.GetOwnedByIdAcrossLocationsAsync(owner.Item1, owner.Item2);
        }

        if (booking is not null && booking.LocationId != scopeAccessor.Current.LocationId)
            return await SendAsync(request, new BusinessScopeCoordinates(
                booking.TenantId, booking.OrganizationId, booking.LocationId), cancellationToken);

        return await mediator.Send(request, cancellationToken);
    }

    public async Task<T> SendAsync<T>(IRequest<T> request, BusinessScopeCoordinates coordinates,
        CancellationToken cancellationToken = default)
    {
        var current = scopeAccessor.Current;
        if (coordinates.TenantId != current.TenantId || coordinates.OrganizationId != current.OrganizationId)
            throw new BusinessAccessDeniedException("A booking cannot select another clinic.");
        if (coordinates.LocationId == current.LocationId)
            return await mediator.Send(request, cancellationToken);

        await using var scope = scopeFactory.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IBusinessScopeInitializer>().Initialize(
            new ResolvedBusinessScope(coordinates.TenantId, coordinates.OrganizationId,
                coordinates.LocationId, current.UserId, current.TenantRole, current.OrganizationRole,
                LocationRole: null)); // Never transfer a salon membership to another salon.
        if (services.GetRequiredService<IAuditActorContext>().OverrideActor is
            { Type: Domain_Layer.Models.SaaS.AuditActorType.Integration, Id: { } integration })
            scope.ServiceProvider.GetRequiredService<IAuditActorContext>().UseIntegrationActor(integration);
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request, cancellationToken);
    }
}
