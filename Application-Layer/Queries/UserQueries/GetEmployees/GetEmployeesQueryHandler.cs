using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Application_Layer.Mapping;
using MediatR;

namespace Application_Layer.Queries.UserQueries.GetEmployees
{
    public class GetEmployeesQueryHandler : IRequestHandler<GetEmployeesQuery, List<EmployeeDTO>>
    {
        private readonly ILocationStaffRepository _locationStaffRepository;
        private readonly IEmployeeServiceEligibilityRepository _eligibilityRepository;
        private readonly IApplicationMapper _mapper;

        public GetEmployeesQueryHandler(
            ILocationStaffRepository locationStaffRepository,
            IEmployeeServiceEligibilityRepository eligibilityRepository,
            IApplicationMapper mapper)
        {
            _locationStaffRepository = locationStaffRepository;
            _eligibilityRepository = eligibilityRepository;
            _mapper = mapper;
        }

        public async Task<List<EmployeeDTO>> Handle(GetEmployeesQuery request, CancellationToken cancellationToken)
        {
            var employees = await _locationStaffRepository.GetActiveEmployeesAsync();

            if (request.EligibleForServiceId is { } serviceId && serviceId != Guid.Empty)
            {
                var eligible = new List<Domain_Layer.Models.UserModel>();
                foreach (var employee in employees)
                {
                    if (await _eligibilityRepository.IsEligibleAsync(employee.Id, serviceId))
                    {
                        eligible.Add(employee);
                    }
                }

                employees = eligible;
            }

            return _mapper.ToEmployeeDtoList(employees);
        }
    }
}
