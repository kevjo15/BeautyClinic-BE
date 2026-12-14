using Application_Layer.DTOs;
using MediatR;

namespace Application_Layer.Queries.GuestBookingQueries.GetPublicBookableEmployees;

/// <summary>
/// Medarbetare som en besökare kan välja för en viss behandling. Kräver alltid
/// en behandling — det finns ingen publik väg till hela personallistan.
/// </summary>
public sealed record GetPublicBookableEmployeesQuery(Guid ServiceId)
    : IRequest<List<PublicEmployeeDTO>>;
