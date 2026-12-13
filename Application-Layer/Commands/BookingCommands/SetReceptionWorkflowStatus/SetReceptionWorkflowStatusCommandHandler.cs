using Application_Layer.Common;
using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.BookingCommands.SetReceptionWorkflowStatus;

public sealed class SetReceptionWorkflowStatusCommandHandler
    : IRequestHandler<SetReceptionWorkflowStatusCommand, OperationResult<BookingDTO>>
{
    private readonly IBookingMutationLock _mutationLock;
        private readonly IApplicationTransactionManager _transactions;
        private readonly IBookingRepository _bookings;
    private readonly IBookingAuthorizationService _authorization;
    private readonly IAuditEventWriter _audit;
    private readonly IApplicationMapper _mapper;

    public SetReceptionWorkflowStatusCommandHandler(
        IBookingRepository bookings,
        IBookingAuthorizationService authorization,
        IAuditEventWriter audit,
        IApplicationMapper mapper, IBookingMutationLock mutationLock, IApplicationTransactionManager transactions)
    {
            _mutationLock = mutationLock; _transactions = transactions;
        _bookings = bookings;
        _authorization = authorization;
        _audit = audit;
        _mapper = mapper;
    }

    public async Task<OperationResult<BookingDTO>> Handle(
        SetReceptionWorkflowStatusCommand request,
        CancellationToken cancellationToken)
    {
        try
        {
            _authorization.EnsureCanOperateReception();
        }
        catch (BusinessAccessDeniedException)
        {
            await _audit.AppendBestEffortAsync(new AuditEventDraft(
                AuditActions.BookingWorkflowStatusChanged,
                AuditTargetTypes.Booking,
                request.BookingId.ToString(),
                AuditOutcome.Denied,
                IncludeLocation: true), cancellationToken);
            throw;
        }

        await using var bookingLease = await _mutationLock.AcquireAsync(request.BookingId, cancellationToken);
        await using var transaction = await _transactions.BeginAsync(ApplicationTransactionIsolation.Serializable, cancellationToken);
        var booking = await _bookings.GetByIdForReceptionAsync(request.BookingId);
        if (booking is null)
        {
            return OperationResult<BookingDTO>.Failure(
                "Booking not found.", OperationFailureType.NotFound);
        }

        if (booking.Status == request.Status)
        {
            return OperationResult<BookingDTO>.Success(_mapper.ToBookingDto(booking));
        }

        if (!IsAllowedTransition(booking.Status, request.Status))
        {
            return OperationResult<BookingDTO>.Failure(
                "Besökets status kan inte ändras på det sättet.",
                OperationFailureType.Conflict);
        }

        var previousStatus = booking.Status;
        booking.Status = request.Status;
        _audit.StageMandatory(new AuditEventDraft(
            AuditActions.BookingWorkflowStatusChanged,
            AuditTargetTypes.Booking,
            booking.Id.ToString(),
            AuditOutcome.Success,
            AuditMetadata.WorkflowStatus(previousStatus.ToString(), request.Status.ToString()),
            IncludeLocation: true));
        await _bookings.UpdateAsync(booking);
        await transaction.CommitAsync(cancellationToken);

        return OperationResult<BookingDTO>.Success(_mapper.ToBookingDto(booking));
    }

    private static bool IsAllowedTransition(BookingStatus current, BookingStatus target) =>
        (current, target) switch
        {
            (BookingStatus.Active, BookingStatus.Arrived) => true,
            (BookingStatus.Arrived, BookingStatus.Active) => true,
            (BookingStatus.Arrived, BookingStatus.InProgress) => true,
            (BookingStatus.InProgress, BookingStatus.Arrived) => true,
            (BookingStatus.InProgress, BookingStatus.Completed) => true,
            _ => false,
        };
}
