using Application_Layer.DTOs;
using Application_Layer.Interfaces;
using Domain_Layer.Common;
using MediatR;

namespace Application_Layer.Commands.OrganizationAdministration.InviteStaff;

public sealed record InviteStaffCommand(
    Guid LocationId,
    string FirstName,
    string LastName,
    string Email,
    StaffInvitationRole Role = StaffInvitationRole.Employee)
    : IRequest<OperationResult<StaffInvitationResultDTO>>;
