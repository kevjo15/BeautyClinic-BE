using Microsoft.Extensions.Logging;
using MediatR;
using Application_Layer.Common;
using Application_Layer.Mapping;
using Application_Layer.Interfaces;
using Application_Layer.Commands.NotificationCommands.CreateNotification;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;

namespace Application_Layer.Commands.BookingCommands.UpdateBooking
{
    public class UpdateBookingCommandHandler : IRequestHandler<UpdateBookingCommand, OperationResult<BookingModel>>
    {
        private readonly IBookingMutationLock _mutationLock;
        private readonly IBookingRepository _bookingRepository;
        private readonly IApplicationMapper _mapper;
        private readonly IServiceRepository _serviceRepository;
        private readonly IMediator _mediator;
        private readonly INotificationService _notificationService;
        private readonly IBookingAuthorizationService _authorization;
        private readonly ILocationStaffRepository _locationStaffRepository;
        private readonly IEmployeeServiceEligibilityRepository _eligibilityRepository;
        private readonly IWorkingTimeService _workingTime;
        private readonly IAuditEventWriter _audit;
        private readonly ICustomerRecordRepository _customerRecords;
        private readonly IApplicationTransactionManager _transactions;
        private readonly IConversationRepository _conversations;
        private readonly ILogger<UpdateBookingCommandHandler> _logger;

        public UpdateBookingCommandHandler(
            IBookingRepository bookingRepository,
            IApplicationMapper mapper,
            IServiceRepository serviceRepository,
            IMediator mediator,
            INotificationService notificationService,
            IBookingAuthorizationService authorization,
            ILocationStaffRepository locationStaffRepository,
            IEmployeeServiceEligibilityRepository eligibilityRepository,
            IWorkingTimeService workingTime,
            IAuditEventWriter audit,
            ICustomerRecordRepository customerRecords, IApplicationTransactionManager transactions,
            IConversationRepository conversations, ILogger<UpdateBookingCommandHandler> logger, IBookingMutationLock mutationLock)
        {
            _mutationLock = mutationLock;
            _bookingRepository = bookingRepository;
            _mapper = mapper;
            _serviceRepository = serviceRepository;
            _mediator = mediator;
            _notificationService = notificationService;
            _authorization = authorization;
            _locationStaffRepository = locationStaffRepository;
            _eligibilityRepository = eligibilityRepository;
            _workingTime = workingTime;
            _audit = audit;
            _customerRecords = customerRecords;
            _transactions = transactions; _conversations = conversations; _logger = logger;
        }

        public async Task<OperationResult<BookingModel>> Handle(UpdateBookingCommand request, CancellationToken cancellationToken)
        {
            if (request.Booking.ServiceId == Guid.Empty)
            {
                return OperationResult<BookingModel>.Failure("ServiceId is required and cannot be empty.");
            }

            var booking = await _bookingRepository.GetByIdAsync(request.Id);
            if (booking == null)
            {
                return OperationResult<BookingModel>.Failure(
                    $"Booking with ID {request.Id} was not found.",
                    OperationFailureType.NotFound);
            }

            if (!await BookingOwnership.IsOwnedByAsync(booking, request.RequestingUserId, _customerRecords))
            {
                if (request.CanManageBooking)
                {
                    try
                    {
                        _authorization.EnsureCanManageBookings();
                    }
                    catch (BusinessAccessDeniedException)
                    {
                        await _audit.AppendBestEffortAsync(new AuditEventDraft(
                            AuditActions.BookingUpdated,
                            AuditTargetTypes.Booking,
                            booking.Id.ToString(),
                            AuditOutcome.Denied,
                            IncludeLocation: true), cancellationToken);
                        throw;
                    }
                }
                else
                {
                    return OperationResult<BookingModel>.Failure(
                        $"Booking with ID {request.Id} was not found.",
                        OperationFailureType.NotFound);
                }
            }

            string serviceName;
            {
                await using var bookingLease = await _mutationLock.AcquireAsync(request.Id, cancellationToken);
                await using var transaction = await _transactions.BeginAsync(ApplicationTransactionIsolation.Serializable, cancellationToken);
                // Read again under the transaction; the authorization read must not
                // become a stale entity that overwrites a concurrent lifecycle change.
                booking = await _bookingRepository.GetByIdAsync(request.Id);
                if (booking is null)
                    return OperationResult<BookingModel>.Failure("Bokningen kunde inte hittas.", OperationFailureType.NotFound);

                var changesTreatment = request.Booking.ServiceId != booking.ServiceId;
                var changesEmployee = !string.Equals(request.Booking.EmployeeId, booking.EmployeeId, StringComparison.Ordinal);
                if (changesTreatment && booking.PaymentStatus == PaymentStatus.PaidInFull)
                    return OperationResult<BookingModel>.Failure("En betald bokning kan inte byta behandling. Kontakta kliniken.");
                if (changesTreatment || changesEmployee)
                {
                    if (!request.CanManageBooking)
                        return OperationResult<BookingModel>.Failure("Vid ombokning behålls behandling och medarbetare.");
                    _authorization.EnsureCanManageBookings();
                }

                if (booking.Status != BookingStatus.Active)
                {
                    return OperationResult<BookingModel>.Failure(
                        "Bokningen går inte längre att ändra.",
                        OperationFailureType.Validation);
                }

                if (request.Booking.StartTime <= SwedishTime.Now)
                {
                    return OperationResult<BookingModel>.Failure(
                        "Välj en giltig kommande tid.",
                        OperationFailureType.Validation);
                }

                var service = await _serviceRepository.GetServiceByIdAsync(request.Booking.ServiceId);
                if (service == null)
                {
                    return OperationResult<BookingModel>.Failure(
                        "Service not found.",
                        OperationFailureType.NotFound);
                }

                if (service.Duration <= TimeSpan.Zero)
                    return OperationResult<BookingModel>.Failure("Behandlingen går inte att boka just nu.");
                request.Booking.EndTime = request.Booking.StartTime.Add(service.Duration);

                if (!string.IsNullOrWhiteSpace(request.Booking.EmployeeId) &&
                    (!await _locationStaffRepository.IsActiveEmployeeAsync(request.Booking.EmployeeId) ||
                     // ADR 0012: eligibility kontrolleras mot behandlingen bokningen ändras till.
                     !await _eligibilityRepository.IsEligibleAsync(request.Booking.EmployeeId, service.Id)))
                {
                    return OperationResult<BookingModel>.Failure(
                        "Employee not found.",
                        OperationFailureType.NotFound);
                }

                // ADR 0013: den nya tiden måste ligga inom arbetsdag utan frånvaro.
                if (!string.IsNullOrWhiteSpace(request.Booking.EmployeeId) &&
                    !await _workingTime.IsWithinWorkingTimeAsync(
                        request.Booking.EmployeeId, request.Booking.StartTime, request.Booking.EndTime))
                {
                    return OperationResult<BookingModel>.Failure(
                        "Den valda tiden är inte längre tillgänglig. Välj en annan tid.");
                }

                if (!string.IsNullOrEmpty(request.Booking.EmployeeId))
                {
                    var hasConflict = await _bookingRepository.HasConflictAsync(
                        booking.Id, request.Booking.EmployeeId, request.Booking.StartTime, request.Booking.EndTime);
                    if (hasConflict)
                        return OperationResult<BookingModel>.Failure(
                            "Medarbetaren har redan en bokning på den valda tiden.",
                            OperationFailureType.Conflict);
                }

                if (booking.StartTime != request.Booking.StartTime || booking.EndTime != request.Booking.EndTime)
                    booking.ReminderSentAt = null;
                var previousEmployeeId = booking.EmployeeId;
                _mapper.UpdateBookingModel(request.Booking, booking);
                booking.EndTime = request.Booking.EndTime;
                if (previousEmployeeId != booking.EmployeeId && booking.ConversationId is { } conversationId)
                {
                    var conversation = await _conversations.GetByIdAsync(conversationId);
                    if (conversation is not null)
                    {
                        conversation.ParticipantIds = new[] { booking.UserId, booking.EmployeeId }
                            .Where(id => Guid.TryParse(id, out _)).Select(id => Guid.Parse(id!)).Distinct().ToList();
                        await _conversations.UpdateAsync(conversation);
                    }
                }

                _audit.StageMandatory(new AuditEventDraft(
                    AuditActions.BookingUpdated,
                    AuditTargetTypes.Booking,
                    booking.Id.ToString(),
                    AuditOutcome.Success,
                    IncludeLocation: true));
                await _bookingRepository.UpdateAsync(booking);
                serviceName = service.Name;
                await transaction.CommitAsync(cancellationToken);
            } // Release the SQL transaction and booking lock before delivery can wait.



            var title = "Bokningsändring";
            var message = $"Din bokning för {serviceName} " +
                          $"({booking.StartTime:yyyy-MM-dd HH:mm}) har uppdaterats.";

            try
            {
                if (!string.IsNullOrWhiteSpace(booking.UserId))
                {
                    var notificationCmd = new CreateNotificationCommand
                    {
                        Title = title,
                        Message = message,
                        UserId = booking.UserId,
                        Type = NotificationType.BookingUpdated,
                        BookingId = booking.Id
                    };
                    await _mediator.Send(notificationCmd);

                    await _notificationService.SendBookingNotificationAsync(
                        booking.UserId,
                        title,
                        message,
                        NotificationType.BookingUpdated,
                        booking.Id,
                        NotificationDeliveryScope.FromBooking(booking)
                    );
                }
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Booking {BookingId} updated but fast notification delivery failed", booking.Id);
            }

            return OperationResult<BookingModel>.Success(booking);
        }
    }
}
