using Application_Layer.DTOs;
using MediatR;

namespace Application_Layer.Queries.UserQueries.GetMyBusinessContext;

public sealed record GetMyBusinessContextQuery : IRequest<BusinessContextDTO>;
