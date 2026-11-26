using MediatR;

namespace CleanArchCqrs.Application.Users.Queries.GetMe;

public sealed record GetMeQuery : IRequest<MeDto?>;
