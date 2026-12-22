using Keyloop.Scheduler.Domain.Enums;

namespace Keyloop.Scheduler.Application.Lookups;

public sealed record ListServiceTypesQuery;

public sealed record ServiceTypeDto(Guid Id, string Name, int DurationMinutes, BayType RequiredBayType);
