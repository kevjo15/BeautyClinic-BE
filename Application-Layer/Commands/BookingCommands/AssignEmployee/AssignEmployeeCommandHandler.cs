using Application_Layer.Common;
using Application_Layer.Interfaces;
using Application_Layer.DTOs;
using Application_Layer.Mapping;
using Domain_Layer.Common;
using Domain_Layer.Models;
using Domain_Layer.Models.SaaS;
using MediatR;

namespace Application_Layer.Commands.BookingCommands.AssignEmployee
{
    public class AssignEmployeeCommandHandler : IRequestHandler<AssignEmployeeCommand, OperationResult<BookingDTO>>
    {
        private readonly IBookingMutationLock _mutationLock;
        private readonly IBookingRepository _bookingRepository;
        private readonly IConversationRepository _conversationRepository;
        private readonly IApplicationMapper _mapper;
        private readonly IBookingAuthorizationService _authorization;
        private readonly ILocationStaffRepository _locationStaffRepository;
        private readonly IEmployeeServiceEligibilityRepository _eligibilityRepository;
        private readonly IWorkingTimeService _workingTime;
        private readonly IAuditEventWriter _audit;
        private readonly IApplicationTransactionManager _transactions;

        public AssignEmployeeCommandHandler(
            IBookingRepository bookingRepository,
            IConversationRepository conversationRepository,
            IApplicationMapper mapper,
            IBookingAuthorizationService authorization,
            ILocationStaffRepository locationStaffRepository,
            IEmployeeServiceEligibilityRepository eligibilityRepository,
            IWorkingTimeService workingTime,
            IAuditEventWriter audit,
            IApplicationTransactionManager transactions, IBookingMutationLock mutationLock)
        {
            _mutationLock = mutationLock;
            _bookingRepository = bookingRepository;
            _conversationRepository = conversationRepository;
            _mapper = mapper;
            _authorization = authorization;
            _locationStaffRepository = locationStaffRepository;
            _eligibilityRepository = eligibilityRepository;
            _workingTime = workingTime;
            _audit = audit;
            _transactions = transactions;
        }

        public async Task<OperationResult<BookingDTO>> Handle(AssignEmployeeCommand request, CancellationToken cancellationToken)
        {
            try
            {
                _authorization.EnsureCanManageBookings();
            }
            catch (BusinessAccessDeniedException)
            {
                await _audit.AppendBestEffortAsync(new AuditEventDraft(
                    AuditActions.BookingEmployeeAssigned,
                    AuditTargetTypes.Booking,
                    request.BookingId.ToString(),
                    AuditOutcome.Denied,
                    IncludeLocation: true), cancellationToken);
                throw;
            }

            if (!await _locationStaffRepository.IsActiveEmployeeAsync(request.EmployeeId))
            {
                return OperationResult<BookingDTO>.Failure(
                    "Employee not found.",
                    OperationFailureType.NotFound);
            }

            await using var bookingLease = await _mutationLock.AcquireAsync(request.BookingId, cancellationToken);
            await using var transaction = await _transactions.BeginAsync(
                ApplicationTransactionIsolation.Serializable, cancellationToken);
            var booking = await _bookingRepository.GetByIdAsync(request.BookingId);
            if (booking == null)
            {
                return OperationResult<BookingDTO>.Failure($"Booking {request.BookingId} not found.");
            }
            if (booking.Status != BookingStatus.Active)
                return OperationResult<BookingDTO>.Failure("Bokningen kan inte ändras i sitt nuvarande läge.", OperationFailureType.Conflict);


            // ADR 0012: samma svar som okänd anställd — eligibility-saknad ska inte
            // gå att skilja från att personen inte finns på filialen.
            if (!await _eligibilityRepository.IsEligibleAsync(request.EmployeeId, booking.ServiceId))
            {
                return OperationResult<BookingDTO>.Failure(
                    "Employee not found.",
                    OperationFailureType.NotFound);
            }

            // ADR 0013: den nya medarbetaren måste arbeta (och inte vara frånvarande)
            // under bokningens tid.
            if (!await _workingTime.IsWithinWorkingTimeAsync(
                    request.EmployeeId, booking.StartTime, booking.EndTime))
            {
                return OperationResult<BookingDTO>.Failure(
                    "Den valda tiden är inte längre tillgänglig. Välj en annan tid.");
            }

            // ADR 0015: konfliktkontroll, eventuell conversation, booking och audit
            // delar samma serializable transaktion.


            var hasConflict = await _bookingRepository.HasConflictAsync(
                booking.Id, request.EmployeeId, booking.StartTime, booking.EndTime);
            if (hasConflict)
            {
                await transaction.RollbackAsync(cancellationToken);
                return OperationResult<BookingDTO>.Failure("Medarbetaren har redan en bokning på den valda tiden.");
            }

            var previousEmployeeId = booking.EmployeeId;
            booking.EmployeeId = request.EmployeeId;

            // Create conversation if it does not exist
            if (!booking.ConversationId.HasValue)
            {
                var participantIds = new List<Guid>();
                if (Guid.TryParse(booking.UserId, out var patientGuid))
                {
                    participantIds.Add(patientGuid);
                }
                if (Guid.TryParse(request.EmployeeId, out var employeeGuid))
                {
                    participantIds.Add(employeeGuid);
                }

                var conversation = new ConversationModel
                {
                    Id = Guid.NewGuid(),
                    ParticipantIds = participantIds,
                    CreatedAt = DateTime.UtcNow
                };

                await _conversationRepository.CreateAsync(conversation);
                booking.ConversationId = conversation.Id;
            }

            else
            {
                var conversation = await _conversationRepository.GetByIdAsync(booking.ConversationId.Value);
                if (conversation is not null)
                {
                    conversation.ParticipantIds = new[] { booking.UserId, booking.EmployeeId }
                        .Where(id => Guid.TryParse(id, out _)).Select(id => Guid.Parse(id!)).Distinct().ToList();
                    await _conversationRepository.UpdateAsync(conversation);
                }
            }

            _audit.StageMandatory(new AuditEventDraft(
                AuditActions.BookingEmployeeAssigned,
                AuditTargetTypes.Booking,
                booking.Id.ToString(),
                AuditOutcome.Success,
                AuditMetadata.Assignment(previousEmployeeId, request.EmployeeId),
                IncludeLocation: true));
            await _bookingRepository.UpdateAsync(booking);
            await transaction.CommitAsync(cancellationToken);
            return OperationResult<BookingDTO>.Success(_mapper.ToBookingDto(booking));
        }
    }
}
