using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.OrganizationAdministration.SetEmployeeLocationMembership;

public sealed record SetEmployeeLocationMembershipCommand(
    Guid LocationId,
    string UserId,
    bool IsAssigned) : IRequest<OperationResult>;
