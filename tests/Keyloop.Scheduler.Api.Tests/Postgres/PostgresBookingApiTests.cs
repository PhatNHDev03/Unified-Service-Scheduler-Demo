using System.Net;
using System.Text.Json;
using Keyloop.Scheduler.Api.Tests.Fixtures;
using Keyloop.Scheduler.Application.Abstractions;
using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Application.Telemetry;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using static Keyloop.Scheduler.Api.Tests.Fixtures.ApiTestHelpers;

namespace Keyloop.Scheduler.Api.Tests.Postgres;

/// <summary>The real thing: HTTP in front, PostgreSQL behind, real parallel requests.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class PostgresBookingApiTests
{
    private static readonly Guid EvBatteryCheck = Guid.Parse("44444444-4444-4444-4444-444444444447");

    private readonly PostgresFixture _postgres;

    public PostgresBookingApiTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private async Task<SchedulerApiFactory> CreateFactoryAsync(
        Action<IServiceCollection>? configure = null, IClock? clock = null, int? maxPoolSize = null, CapturingLoggerProvider? logs = null)
    {
        var connectionString = await _postgres.CreateDatabaseAsync(seed: false);
        if (maxPoolSize is { } size)
        {
            connectionString = new NpgsqlConnectionStringBuilder(connectionString) { MaxPoolSize = size }.ConnectionString;
        }

        return new()
        {
            ConnectionString = connectionString,
            Clock = clock ?? new FixedClock(Now),
            ConfigureTestServices = configure,
            ConfigureLogging = logs is null ? null : logging => logging.AddProvider(logs),
        };
    }

    // The API seeds in Development, so the factory (Development) starts with the demo data.
    private static async Task<List<Guid>> AddVehiclesAsync(SchedulerApiFactory factory, int count)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
        var ids = new List<Guid>();
        for (var i = 1; i <= count; i++)
        {
            var vehicle = new Vehicle(Guid.NewGuid(), Customer1, $"KLPARALLEL{i:D7}", "Make", "Model", 2020);
            ids.Add(vehicle.Id);
            db.Vehicles.Add(new VehicleRow
            {
                Id = vehicle.Id, CustomerId = vehicle.CustomerId, Vin = vehicle.Vin,
                Make = vehicle.Make, Model = vehicle.Model, Year = vehicle.Year,
            });
        }

        await db.SaveChangesAsync();
        return ids;
    }

    [Fact]
    public async Task StartupOnAnEmptyDatabase_AppliesTheMigrationAndSeedsTheDemoData()
    {
        using var factory = await CreateFactoryAsync();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/v1/dealerships");
        using var body = await ReadJson(response);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body.RootElement.GetProperty("items").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public async Task ReadOnlyEndpoints_AnswerTheSameAsTheInMemoryStore()
    {
        using var postgres = await CreateFactoryAsync();
        using var memory = new SchedulerApiFactory { Clock = new FixedClock(Now) };
        using var postgresClient = postgres.CreateClient();
        using var memoryClient = memory.CreateClient();

        foreach (var url in new[]
        {
            "/v1/dealerships",
            "/v1/dealerships?limit=1",
            "/v1/dealerships?limit=1&cursor=EREREREREREREREREREREQ",
            "/v1/dealerships?isActive=true",
            "/v1/service-types",
            $"/v1/customers/{Customer1}/vehicles",
            $"/v1/customers/{Customer2}/vehicles",
            $"/v1/availability?dealershipId={Saigon}&serviceTypeId={OilChange}&date=2027-01-12",
            $"/v1/availability?dealershipId={London}&serviceTypeId={BrakeService}&date=2027-07-12",
        })
        {
            var expected = await memoryClient.GetStringAsync(url);
            var actual = await postgresClient.GetStringAsync(url);
            actual.ShouldBe(expected, url);
        }
    }

    [Fact]
    public async Task Booking_IsStoredReadBackAndRemovedFromAvailability()
    {
        using var factory = await CreateFactoryAsync();
        using var client = factory.CreateClient();
        var before = await AvailableStarts(client, Saigon, BrakeService);

        using var created = await PostBooking(client, Saigon, Customer1, Camry, BrakeService, Utc(3));
        using var createdBody = await ReadJson(created);
        using var fetched = await client.GetAsync(created.Headers.Location);
        using var fetchedBody = await ReadJson(fetched);
        var after = await AvailableStarts(client, Saigon, BrakeService);

        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        fetched.StatusCode.ShouldBe(HttpStatusCode.OK);
        fetchedBody.RootElement.GetRawText().ShouldBe(createdBody.RootElement.GetRawText());
        before.Except(after).ShouldBe([Utc(1, 45), Utc(2), Utc(2, 15), Utc(2, 30), Utc(2, 45), Utc(3), Utc(3, 15), Utc(3, 30), Utc(3, 45), Utc(4), Utc(4, 15)]);
    }

    [Fact]
    public async Task Booking_OverlappingVehicleOrFullyBookedSlot_Returns409()
    {
        using var factory = await CreateFactoryAsync();
        using var client = factory.CreateClient();
        (await PostBooking(client, Saigon, Customer1, Camry, BrakeService, Utc(3))).StatusCode.ShouldBe(HttpStatusCode.Created);

        using var sameVehicle = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(3, 30));
        using var onlyLiftBayTaken = await PostBooking(client, Saigon, Customer1, CrV, BrakeService, Utc(3, 30));
        using var sameVehicleBody = await ReadJson(sameVehicle);
        using var liftBody = await ReadJson(onlyLiftBayTaken);

        sameVehicle.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        sameVehicleBody.RootElement.GetProperty("code").GetString().ShouldBe("vehicle_already_booked");
        onlyLiftBayTaken.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        liftBody.RootElement.GetProperty("code").GetString().ShouldBe("no_resources_available");
        liftBody.RootElement.GetProperty("suggestedSlots").GetArrayLength().ShouldBe(3);
    }

    [Fact]
    public async Task Booking_SixteenParallelRequestsForTheOnlyLiftBay_ExactlyOneSucceeds()
    {
        using var factory = await CreateFactoryAsync();
        var vehicles = await AddVehiclesAsync(factory, 16);
        using var client = factory.CreateClient();

        var responses = await Task.WhenAll(vehicles.Select(v =>
            Task.Run(() => PostBooking(client, Saigon, Customer1, v, BrakeService, Utc(3)))));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(15);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
        (await db.Appointments.CountAsync()).ShouldBe(1);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    /// <summary>
    /// Review finding P-1: the "no resources" answer looks for alternative slots, which needs a connection of its own. Doing
    /// that while the attempt's transaction is still open means every such request holds one connection and waits for a
    /// second one: with a full pool nobody can go on, and after the 15 s pool timeout the client gets a 5xx instead of 409.
    /// The pool holds one connection, so the fault shows with a single request and does not depend on how the parallel
    /// ones happen to overlap (review finding R-3).
    /// </summary>
    [Fact]
    public async Task Booking_MoreParallelRequestsForAFullSlotThanThePoolHasConnections_AreAll409()
    {
        using var factory = await CreateFactoryAsync(maxPoolSize: 1);
        var vehicles = await AddVehiclesAsync(factory, 9);
        using var client = factory.CreateClient();
        using var holder = await PostBooking(client, Saigon, Customer1, Camry, BrakeService, Utc(3)); // the only lift bay
        holder.StatusCode.ShouldBe(HttpStatusCode.Created);

        using var alone = await PostBooking(client, Saigon, Customer1, vehicles[0], BrakeService, Utc(3));
        alone.StatusCode.ShouldBe(HttpStatusCode.Conflict, await alone.Content.ReadAsStringAsync());

        var responses = await Task.WhenAll(vehicles.Skip(1).Select(v =>
            Task.Run(() => PostBooking(client, Saigon, Customer1, v, BrakeService, Utc(3)))));

        Describe(responses).ShouldBe("409x8");
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task Booking_SixteenParallelRequestsWithTwoGeneralBays_ExactlyTwoSucceedOnDifferentResources()
    {
        using var factory = await CreateFactoryAsync();
        var vehicles = await AddVehiclesAsync(factory, 16);
        using var client = factory.CreateClient();

        var responses = await Task.WhenAll(vehicles.Select(v =>
            Task.Run(() => PostBooking(client, Saigon, Customer1, v, OilChange, Utc(2)))));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(2);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(14);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
        var stored = await db.Appointments.ToListAsync();
        stored.Count.ShouldBe(2);
        stored.Select(a => a.TechnicianId).Distinct().Count().ShouldBe(2);
        stored.Select(a => a.ServiceBayId).Distinct().Count().ShouldBe(2);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    /// <summary>
    /// The first real run (review finding C-9) showed that without row locks two inserts that conflict on the same
    /// technician or bay wait for each other's in-progress index entry, which PostgreSQL resolves as a deadlock only
    /// after <c>deadlock_timeout</c> (1 s). With 16 requests that chained into 40+ s and a deadlock victim used up one of
    /// the 3 attempts, so "exactly 2 of 16" was not reliable. The booking transaction now locks the vehicle, technician
    /// and bay rows in a fixed order before inserting, so contenders queue instead of deadlocking.
    /// </summary>
    [Fact]
    public async Task Booking_SixteenParallelRequestsForOneSlot_AreSerialisedByRowLocksNotResolvedByDeadlockVictims()
    {
        using var probe = new TelemetryProbe();
        using var factory = await CreateFactoryAsync(services =>
        {
            services.RemoveAll<SchedulerTelemetry>();
            services.AddSingleton(probe.Telemetry);
        });
        var vehicles = await AddVehiclesAsync(factory, 16);
        using var client = factory.CreateClient();
        var started = DateTimeOffset.UtcNow;

        var responses = await Task.WhenAll(vehicles.Select(v =>
            Task.Run(() => PostBooking(client, Saigon, Customer1, v, OilChange, Utc(2)))));
        var elapsed = DateTimeOffset.UtcNow - started;

        Describe(responses).ShouldBe("201x2, 409x14");
        probe.Sum("booking_conflicts_total", ("constraint", "deadlock")).ShouldBe(0, "no request may have been a deadlock victim");
        probe.Sum("booking_conflicts_total", ("constraint", "lock_timeout")).ShouldBe(0, "nor have given up waiting for a lock");
        elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10), "one deadlock_timeout alone is 1 s; 16 contenders used to take 40 s");
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task Booking_ParallelRequestsAtOverlappingTimes_NeverDoubleBookAnyResource()
    {
        using var factory = await CreateFactoryAsync();
        var vehicles = await AddVehiclesAsync(factory, 8);
        using var client = factory.CreateClient();
        // Staggered 30-minute jobs overlapping each other: 02:00, 02:15, 02:30 ... 07:45. Three neighbouring requests share
        // a vehicle, so vehicles are contended as well as technicians and bays (review finding P-7).
        var requests = Enumerable.Range(0, 24).Select(i => (Vehicle: vehicles[i / 3], Start: Utc(2).AddMinutes(15 * i))).ToList();

        var responses = await Task.WhenAll(requests.Select(r =>
            Task.Run(() => PostBooking(client, Saigon, Customer1, r.Vehicle, OilChange, r.Start))));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created || r.StatusCode == HttpStatusCode.Conflict);
        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBeGreaterThan(0, "a run that refuses everything proves nothing");
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
        var stored = await db.Appointments.ToListAsync();
        stored.Count.ShouldBe(responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        AssertNoOverlap(stored, a => a.TechnicianId);
        AssertNoOverlap(stored, a => a.ServiceBayId);
        AssertNoOverlap(stored, a => a.VehicleId);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    /// <summary>
    /// Review finding P-6: one vehicle, parallel requests through the API. A gate holds every first attempt just before its
    /// commit until all of them are there, so all have seen the vehicle free: a real race, not requests that happen to arrive
    /// one after another. Same service: all want the same technician and bay, the losers retry and then see the vehicle busy.
    /// Four different services: no technician or bay is shared, so only the vehicle constraint stands between the requests
    /// and four bookings.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Booking_ParallelRequestsForOneVehicle_ExactlyOneSucceedsAndTheRestAreVehicleAlreadyBooked(bool differentServices)
    {
        var services = differentServices
            ? new[] { OilChange, BrakeService, AlignmentService, EvBatteryCheck }
            : Enumerable.Repeat(OilChange, 8).ToArray();
        var gate = CommitGate(services.Length); // one gate for all requests
        using var factory = await CreateFactoryAsync(s => DecorateSessions(s, inner => new ScriptedBookingSessionFactory(inner, gate)));
        using var client = factory.CreateClient();

        var responses = await Task.WhenAll(services.Select(service =>
            Task.Run(() => PostBooking(client, Saigon, Customer1, Camry, service, Utc(2)))));

        Describe(responses).ShouldBe($"201x1, 409x{services.Length - 1}");
        foreach (var refused in responses.Where(r => r.StatusCode == HttpStatusCode.Conflict))
        {
            using var body = await ReadJson(refused);
            body.RootElement.GetProperty("code").GetString().ShouldBe("vehicle_already_booked");
        }

        (await CountAsync(factory, $"SELECT count(*) AS \"Value\" FROM appointments")).ShouldBe(1);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    /// <summary>
    /// Holds each of the first <paramref name="participants"/> sessions just before its commit until all of them are there,
    /// so every one of them has looked and found the slot free. Later sessions (retries) are not held.
    /// </summary>
    private static Func<string, int, Task> CommitGate(int participants)
    {
        var arrived = 0;
        var allArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return async (operation, session) =>
        {
            if (operation != ScriptedBookingSessionFactory.Operations.Commit || session > participants)
            {
                return;
            }

            if (Interlocked.Increment(ref arrived) == participants)
            {
                allArrived.SetResult();
            }

            await allArrived.Task.WaitAsync(TimeSpan.FromSeconds(20));
        };
    }

    /// <summary>Review finding C-11: a lost race is a normal business outcome; nothing may report it as an error.</summary>
    [Fact]
    public async Task Booking_RequestsThatLoseARaceInPostgres_LogNothingAtErrorLevel()
    {
        var logs = new CapturingLoggerProvider();
        var gate = CommitGate(4);
        using var probe = new TelemetryProbe();
        using var factory = await CreateFactoryAsync(
            services =>
            {
                services.RemoveAll<SchedulerTelemetry>();
                services.AddSingleton(probe.Telemetry);
                DecorateSessions(services, inner => new ScriptedBookingSessionFactory(inner, gate));
            },
            logs: logs);
        var vehicles = await AddVehiclesAsync(factory, 4);
        using var client = factory.CreateClient();

        var responses = await Task.WhenAll(vehicles.Select(v =>
            Task.Run(() => PostBooking(client, Saigon, Customer1, v, OilChange, Utc(2)))));

        Describe(responses).ShouldBe("201x2, 409x2");
        probe.Sum("booking_conflicts_total").ShouldBeGreaterThan(0, "the test is only worth something if PostgreSQL refused an insert");
        logs.Entries.Where(e => e.Level >= LogLevel.Error).Select(e => $"{e.Category}[{e.EventId.Id}] {e.Message}").ShouldBeEmpty();
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    /// <summary>The other half of C-11: quietening lost races must not hide a real database failure.</summary>
    [Fact]
    public async Task Booking_UnexpectedDatabaseError_Is500AndStillLoggedAtErrorWithTheCause()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = await CreateFactoryAsync(logs: logs);
        using var client = factory.CreateClient();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION refuse_every_insert() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION 'scripted database failure'; END $$;
                CREATE TRIGGER refuse_every_insert BEFORE INSERT ON appointments
                    FOR EACH ROW EXECUTE FUNCTION refuse_every_insert();
                """);
        }

        using var response = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        body.ShouldNotContain("scripted database failure");
        var error = logs.Entries.Where(e => e.Level >= LogLevel.Error).ShouldHaveSingleItem();
        error.EventId.Id.ShouldBe(1900); // UnhandledException
        error.Exception!.ToString().ShouldContain("scripted database failure");
    }

    /// <summary>Wraps whatever booking session factory the application registered, so a test can watch or pause the real one.</summary>
    private static void DecorateSessions(IServiceCollection services, Func<IBookingSessionFactory, IBookingSessionFactory> decorate)
    {
        var real = services.Single(d => d.ServiceType == typeof(IBookingSessionFactory));
        services.Remove(real);
        services.AddSingleton(sp => decorate((IBookingSessionFactory)(real.ImplementationFactory is { } create
            ? create(sp)
            : ActivatorUtilities.CreateInstance(sp, real.ImplementationType!))));
    }

    [Fact]
    public async Task Cancel_FreesTheSlotInTheDatabaseAndIsIdempotent()
    {
        using var factory = await CreateFactoryAsync();
        using var client = factory.CreateClient();
        using var created = await PostBooking(client, Saigon, Customer1, Camry, BrakeService, Utc(3));
        var location = created.Headers.Location!;
        using (var blocked = await PostBooking(client, Saigon, Customer1, CrV, BrakeService, Utc(3)))
        {
            blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }

        using var first = await client.DeleteAsync(location);
        using var second = await client.DeleteAsync(location);
        using var rebooked = await PostBooking(client, Saigon, Customer1, CrV, BrakeService, Utc(3));

        first.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        second.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        rebooked.StatusCode.ShouldBe(HttpStatusCode.Created);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
        var cancelled = await db.Appointments.SingleAsync(a => a.Status == "Cancelled");
        cancelled.CancelledAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task Cancel_EightParallelRequests_AllReturn204AndStoreOneCancellation()
    {
        using var factory = await CreateFactoryAsync();
        using var client = factory.CreateClient();
        using var created = await PostBooking(client, Saigon, Customer1, Camry, OilChange, Utc(2));
        var location = created.Headers.Location!;

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => client.DeleteAsync(location))));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.NoContent);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
        (await db.Appointments.CountAsync(a => a.Status == "Cancelled")).ShouldBe(1);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    private static async Task<HttpResponseMessage> PostWithKey(HttpClient client, string key, Guid vehicle, string startUtc = "2027-01-12T02:00:00Z")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/appointments")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new
            {
                dealershipId = Saigon, customerId = Customer1, vehicleId = vehicle, serviceTypeId = OilChange, startUtc,
            }),
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task IdempotencyKey_ReplayComesBackFromJsonbAndBooksOnce()
    {
        using var factory = await CreateFactoryAsync();
        using var client = factory.CreateClient();

        using var first = await PostWithKey(client, "k-1", Camry);
        using var second = await PostWithKey(client, "k-1", Camry);
        using var differentBody = await PostWithKey(client, "k-1", Camry, "2027-01-12T03:00:00Z");

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await second.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());
        differentBody.StatusCode.ShouldBe((HttpStatusCode)422);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
        (await db.Appointments.CountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task IdempotencyKey_EightIdenticalParallelRequests_BookExactlyOnce()
    {
        using var factory = await CreateFactoryAsync();
        using var client = factory.CreateClient();

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => PostWithKey(client, "parallel", Camry))));
        var bodies = await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()));

        responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Created);
        bodies.Distinct().Count().ShouldBe(1);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
        (await db.Appointments.CountAsync()).ShouldBe(1);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    /// <summary>Review finding 005-2: the old test sent a 400, which is refused before the claim, so it could never fail.</summary>
    [Fact]
    public async Task IdempotencyKey_BookingThatEndsIn409AfterTheClaim_LeavesNoKeyRowAndTheSameKeyBooksOnceTheSlotIsFree()
    {
        using var factory = await CreateFactoryAsync();
        using var client = factory.CreateClient();
        // The only lift bay is taken, so a Brake booking at the same time passes validation and the claim, then gets 409.
        using var holder = await PostBooking(client, Saigon, Customer1, Camry, BrakeService, Utc(3));
        holder.StatusCode.ShouldBe(HttpStatusCode.Created);

        using var refused = await PostBrakeWithKey(client, "k-409", CrV, Utc(3));

        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await CountAsync(factory, $"SELECT count(*) AS \"Value\" FROM idempotency_keys")).ShouldBe(0, "the 409 rolled the claim back");

        using var cancelled = await client.DeleteAsync(holder.Headers.Location);
        using var retried = await PostBrakeWithKey(client, "k-409", CrV, Utc(3));

        cancelled.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        retried.StatusCode.ShouldBe(HttpStatusCode.Created); // not a replay of the 409, not a 422
        (await CountAsync(factory, $"SELECT count(*) AS \"Value\" FROM idempotency_keys")).ShouldBe(1);
    }

    [Fact]
    public async Task IdempotencyKey_UsedAgainAfterItsTtl_ReplacesTheExpiredRowInsteadOfRefusingTheNewBody()
    {
        var clock = new FixedClock(Now);
        using var factory = await CreateFactoryAsync(clock: clock);
        using var client = factory.CreateClient();
        using var first = await PostWithKey(client, "k-ttl", Camry);
        clock.UtcNow = Now + TimeSpan.FromHours(24) - TimeSpan.FromSeconds(1);
        using var stillFresh = await PostWithKey(client, "k-ttl", Camry, "2027-01-12T03:00:00Z");
        clock.UtcNow = Now + TimeSpan.FromHours(24);

        using var afterTtl = await PostWithKey(client, "k-ttl", Camry, "2027-01-12T03:00:00Z");

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        stillFresh.StatusCode.ShouldBe((HttpStatusCode)422);
        afterTtl.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await CountAsync(factory, $"SELECT count(*) AS \"Value\" FROM idempotency_keys")).ShouldBe(1, "the expired row was purged, not kept next to the new one");
        (await CountAsync(factory, $"SELECT count(*) AS \"Value\" FROM appointments WHERE status = 'Confirmed'")).ShouldBe(2);
        using var body = await ReadJson(afterTtl);
        body.RootElement.GetProperty("startUtc").GetDateTimeOffset().ShouldBe(Utc(3));
    }

    private static async Task<long> CountAsync(SchedulerApiFactory factory, FormattableString sql)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
        return await db.Database.SqlQuery<long>(sql).SingleAsync();
    }

    private static async Task<HttpResponseMessage> PostBrakeWithKey(HttpClient client, string key, Guid vehicle, DateTimeOffset start)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/appointments")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new
            {
                dealershipId = Saigon, customerId = Customer1, vehicleId = vehicle, serviceTypeId = BrakeService,
                startUtc = start.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            }),
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    /// <summary>"201x2, 409x14": the status codes of a batch, so a failure says what really came back (first run: a wall of 500s told nothing).</summary>
    private static string Describe(IEnumerable<HttpResponseMessage> responses) =>
        string.Join(", ", responses.GroupBy(r => (int)r.StatusCode).OrderBy(g => g.Key).Select(g => $"{g.Key}x{g.Count()}"));

    private static void AssertNoOverlap(List<AppointmentRow> rows, Func<AppointmentRow, Guid> resource)
    {
        foreach (var group in rows.GroupBy(resource))
        {
            var ordered = group.OrderBy(a => a.StartUtc).ToList();
            for (var i = 1; i < ordered.Count; i++)
            {
                ordered[i].StartUtc.ShouldBeGreaterThanOrEqualTo(ordered[i - 1].EndUtc, $"resource {group.Key}");
            }
        }
    }
}
