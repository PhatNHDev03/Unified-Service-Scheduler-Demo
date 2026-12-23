using System.Diagnostics;
using Keyloop.Scheduler.Application.Abstractions.Messaging;
using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Application.Common;
using Keyloop.Scheduler.Application.Telemetry;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Domain.Errors;
using Keyloop.Scheduler.Domain.ValueObjects;

namespace Keyloop.Scheduler.Application.Availability;

/// <summary>HLD §5.2: validate the references, then let <see cref="AvailabilitySearcher"/> find the free starts.</summary>
public sealed class GetAvailabilityQueryHandler : IQueryHandler<GetAvailabilityQuery, AvailabilityDto>
{
    private readonly IReadRepository<Dealership, Guid> _dealerships;
    private readonly IReadRepository<ServiceType, Guid> _serviceTypes;
    private readonly AvailabilitySearcher _searcher;
    private readonly SchedulerTelemetry _telemetry;

    public GetAvailabilityQueryHandler(
        IReadRepository<Dealership, Guid> dealerships,
        IReadRepository<ServiceType, Guid> serviceTypes,
        AvailabilitySearcher searcher,
        SchedulerTelemetry telemetry)
    {
        _dealerships = dealerships;
        _serviceTypes = serviceTypes;
        _searcher = searcher;
        _telemetry = telemetry;
    }

    public async Task<Result<AvailabilityDto>> HandleAsync(GetAvailabilityQuery query, CancellationToken ct = default)
    {
        var started = Stopwatch.GetTimestamp();
        var result = await FindAsync(query, ct);
        _telemetry.RecordAvailability(Stopwatch.GetElapsedTime(started));
        return result;
    }

    private async Task<Result<AvailabilityDto>> FindAsync(GetAvailabilityQuery query, CancellationToken ct)
    {
        var dealership = await _dealerships.GetByIdAsync(query.DealershipId, ct);
        if (dealership is null)
        {
            return Result.Failure<AvailabilityDto>(AvailabilityErrors.DealershipNotFound);
        }

        var serviceType = await _serviceTypes.GetByIdAsync(query.ServiceTypeId, ct);
        if (serviceType is null)
        {
            return Result.Failure<AvailabilityDto>(AvailabilityErrors.ServiceTypeNotFound);
        }

        IReadOnlyList<TimeSlot> slots = dealership.IsActive && query.Date < BookingLimits.FirstUnbookableLocalDate
            ? (await _searcher.FindFreeSlotsAsync(dealership, serviceType, query.Date, ct))
                // Booking refuses a start at or after the bound (start_out_of_range): never advertise one.
                .Where(s => s.Start < BookingLimits.MaxStartUtc)
                .ToList()
            : [];

        return Result.Success(new AvailabilityDto(
            dealership.Id,
            serviceType.Id,
            query.Date,
            dealership.TimeZone,
            serviceType.DurationMinutes,
            slots.Select(s => new SlotDto(s.Start, s.End)).ToList()));
    }
}
