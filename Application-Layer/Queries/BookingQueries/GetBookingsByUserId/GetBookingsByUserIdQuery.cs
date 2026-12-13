using Application_Layer.DTOs;
using MediatR;

public class GetBookingsByUserIdQuery : IRequest<List<BookingDTO>>
{
    public string UserId { get; }
    public bool RequireManagementAccess { get; }

    public GetBookingsByUserIdQuery(string userId, bool requireManagementAccess = false)
    {
        UserId = userId;
        RequireManagementAccess = requireManagementAccess;
    }
}
