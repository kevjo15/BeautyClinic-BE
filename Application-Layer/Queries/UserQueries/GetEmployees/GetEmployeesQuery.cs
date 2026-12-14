using Application_Layer.DTOs;
using MediatR;
using System.Collections.Generic;

namespace Application_Layer.Queries.UserQueries.GetEmployees
{
    public class GetEmployeesQuery : IRequest<List<EmployeeDTO>>
    {
        /// <summary>
        /// Valfritt additivt filter (ADR 0012): endast anställda med aktiv
        /// eligibility för behandlingen. Utan filter är svaret oförändrat.
        /// </summary>
        public Guid? EligibleForServiceId { get; init; }
    }
}
