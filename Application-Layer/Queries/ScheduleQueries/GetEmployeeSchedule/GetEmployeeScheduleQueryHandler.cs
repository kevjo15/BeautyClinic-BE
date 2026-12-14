using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using MediatR;

namespace Application_Layer.Queries.ScheduleQueries.GetEmployeeSchedule
{
    public class GetEmployeeScheduleQueryHandler : IRequestHandler<GetEmployeeScheduleQuery, List<EmployeeScheduleDTO>>
    {
        private readonly IEmployeeScheduleRepository _scheduleRepository;
        private readonly IBookingAuthorizationService _authorization;

        public GetEmployeeScheduleQueryHandler(
            IEmployeeScheduleRepository scheduleRepository,
            IBookingAuthorizationService authorization)
        {
            _scheduleRepository = scheduleRepository;
            _authorization = authorization;
        }

        public async Task<List<EmployeeScheduleDTO>> Handle(GetEmployeeScheduleQuery request, CancellationToken cancellationToken)
        {
            _authorization.EnsureCanManageSchedule(request.EmployeeId);
            var schedule = await _scheduleRepository.GetByEmployeeIdAsync(request.EmployeeId);

            return schedule
                .OrderBy(s => s.DayOfWeek)
                .Select(s => new EmployeeScheduleDTO
                {
                    DayOfWeek = s.DayOfWeek,
                    StartTime = s.StartTime,
                    EndTime = s.EndTime,
                    BreakStart = s.BreakStart,
                    BreakEnd = s.BreakEnd
                })
                .ToList();
        }
    }
}
