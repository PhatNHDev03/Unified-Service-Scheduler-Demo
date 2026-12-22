using Npgsql;
using Shouldly;

namespace Keyloop.Scheduler.Api.Tests.Postgres;

/// <summary>The database alone, no application code: proves the constraints are what makes double-booking impossible.</summary>
[Collection(PostgresCollection.Name)]
[Trait("Category", "Docker")]
public sealed class PostgresSchemaTests
{
    private const string Saigon = "11111111-1111-1111-1111-111111111111";
    private const string London = "11111111-1111-1111-1111-111111111112";
    private const string Customer1 = "22222222-2222-2222-2222-222222222222";
    private const string Customer2 = "22222222-2222-2222-2222-222222222223";
    private const string Camry = "33333333-3333-3333-3333-333333333333";
    private const string CrV = "33333333-3333-3333-3333-333333333334";
    private const string Vf8 = "33333333-3333-3333-3333-333333333335";
    private const string OilChange = "44444444-4444-4444-4444-444444444444";
    private const string SaigonTech1 = "66666666-6666-6666-6666-666666666661";
    private const string SaigonTech2 = "66666666-6666-6666-6666-666666666662";
    private const string LondonTech = "66666666-6666-6666-6666-666666666664";
    private const string SaigonBay1 = "77777777-7777-7777-7777-777777777701";
    private const string SaigonBay2 = "77777777-7777-7777-7777-777777777702";
    private const string LondonBay = "77777777-7777-7777-7777-777777777801";

    private readonly PostgresFixture _postgres;

    public PostgresSchemaTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(await _postgres.CreateDatabaseAsync());
        await connection.OpenAsync();
        return connection;
    }

    private static Task<int> InsertAppointment(
        NpgsqlConnection connection,
        string technician,
        string bay,
        string vehicle,
        string start,
        string end,
        string status = "Confirmed",
        string dealership = Saigon,
        string customer = Customer1) =>
        Execute(connection, $"""
            INSERT INTO appointments (id, dealership_id, customer_id, vehicle_id, service_type_id, technician_id,
                                      service_bay_id, start_utc, end_utc, status, created_at, cancelled_at)
            VALUES ('{Guid.NewGuid()}', '{dealership}', '{customer}', '{vehicle}', '{OilChange}', '{technician}',
                    '{bay}', '{start}Z', '{end}Z', '{status}', '2027-01-01T00:00:00Z',
                    {(status == "Cancelled" ? "'2027-01-02T00:00:00Z'" : "NULL")})
            """);

    private static async Task<int> Execute(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<PostgresException> Violation(Task<int> insert) =>
        await Should.ThrowAsync<PostgresException>(insert);

    [Fact]
    public async Task Migration_IsAppliedOnceAndSeedIsPresent()
    {
        await using var connection = await OpenAsync();

        (await ScalarAsync(connection, """SELECT count(*) FROM "__EFMigrationsHistory" """)).ShouldBe(2);
        (await ScalarAsync(connection, "SELECT count(*) FROM dealerships")).ShouldBe(2);
        (await ScalarAsync(connection, "SELECT count(*) FROM technicians")).ShouldBe(8);
        (await ScalarAsync(connection, "SELECT count(*) FROM technician_skills")).ShouldBe(14);
        (await ScalarAsync(connection, "SELECT count(*) FROM service_bays")).ShouldBe(10);
        (await ScalarAsync(connection, "SELECT count(*) FROM vehicles")).ShouldBe(3);
        (await ScalarAsync(connection, "SELECT count(*) FROM appointments")).ShouldBe(0);
    }

    [Fact]
    public async Task OverlappingTechnician_IsRejectedByExclusionConstraint()
    {
        await using var connection = await OpenAsync();
        await InsertAppointment(connection, SaigonTech1, SaigonBay1, Camry, "2027-01-12T02:00:00", "2027-01-12T03:00:00");

        var error = await Violation(InsertAppointment(
            connection, SaigonTech1, SaigonBay2, CrV, "2027-01-12T02:30:00", "2027-01-12T03:30:00"));

        error.SqlState.ShouldBe("23P01");
        error.ConstraintName.ShouldBe("ex_technician_no_overlap");
    }

    [Fact]
    public async Task OverlappingBay_IsRejectedByExclusionConstraint()
    {
        await using var connection = await OpenAsync();
        await InsertAppointment(connection, SaigonTech1, SaigonBay1, Camry, "2027-01-12T02:00:00", "2027-01-12T03:00:00");

        var error = await Violation(InsertAppointment(
            connection, SaigonTech2, SaigonBay1, CrV, "2027-01-12T02:30:00", "2027-01-12T03:30:00"));

        error.SqlState.ShouldBe("23P01");
        error.ConstraintName.ShouldBe("ex_bay_no_overlap");
    }

    [Fact]
    public async Task OverlappingVehicle_IsRejectedByExclusionConstraint()
    {
        await using var connection = await OpenAsync();
        await InsertAppointment(connection, SaigonTech1, SaigonBay1, Camry, "2027-01-12T02:00:00", "2027-01-12T03:00:00");

        var error = await Violation(InsertAppointment(
            connection, SaigonTech2, SaigonBay2, Camry, "2027-01-12T02:30:00", "2027-01-12T03:30:00"));

        error.SqlState.ShouldBe("23P01");
        error.ConstraintName.ShouldBe("ex_vehicle_no_overlap");
    }

    [Theory]
    [InlineData("2027-01-12T03:00:00", "2027-01-12T04:00:00")] // starts exactly when the first ends
    [InlineData("2027-01-12T01:00:00", "2027-01-12T02:00:00")] // ends exactly when the first starts
    public async Task AdjacentAppointment_IsAccepted(string start, string end)
    {
        await using var connection = await OpenAsync();
        await InsertAppointment(connection, SaigonTech1, SaigonBay1, Camry, "2027-01-12T02:00:00", "2027-01-12T03:00:00");

        var inserted = await InsertAppointment(connection, SaigonTech1, SaigonBay1, Camry, start, end);

        inserted.ShouldBe(1);
    }

    [Theory]
    [InlineData("2027-01-12T02:00:00", "2027-01-12T03:00:00")] // identical
    [InlineData("2027-01-12T02:15:00", "2027-01-12T02:45:00")] // contained
    [InlineData("2027-01-12T01:30:00", "2027-01-12T02:30:00")] // overlaps the start
    [InlineData("2027-01-12T01:00:00", "2027-01-12T04:00:00")] // contains
    public async Task AnyOverlapShape_IsRejected(string start, string end)
    {
        await using var connection = await OpenAsync();
        await InsertAppointment(connection, SaigonTech1, SaigonBay1, Camry, "2027-01-12T02:00:00", "2027-01-12T03:00:00");

        var error = await Violation(InsertAppointment(connection, SaigonTech1, SaigonBay2, CrV, start, end));

        error.SqlState.ShouldBe("23P01");
    }

    [Fact]
    public async Task CancelledAppointment_DoesNotBlockTheSlot()
    {
        await using var connection = await OpenAsync();
        await InsertAppointment(
            connection, SaigonTech1, SaigonBay1, Camry, "2027-01-12T02:00:00", "2027-01-12T03:00:00", status: "Cancelled");

        var inserted = await InsertAppointment(
            connection, SaigonTech1, SaigonBay1, Camry, "2027-01-12T02:00:00", "2027-01-12T03:00:00");

        inserted.ShouldBe(1);
    }

    [Fact]
    public async Task CancellingAnAppointment_FreesTheSlotForAnotherBooking()
    {
        await using var connection = await OpenAsync();
        await InsertAppointment(connection, SaigonTech1, SaigonBay1, Camry, "2027-01-12T02:00:00", "2027-01-12T03:00:00");
        (await Violation(InsertAppointment(
            connection, SaigonTech1, SaigonBay1, CrV, "2027-01-12T02:00:00", "2027-01-12T03:00:00"))).SqlState.ShouldBe("23P01");

        await Execute(connection, "UPDATE appointments SET status = 'Cancelled', cancelled_at = now()");

        (await InsertAppointment(
            connection, SaigonTech1, SaigonBay1, CrV, "2027-01-12T02:00:00", "2027-01-12T03:00:00")).ShouldBe(1);
    }

    /// <summary>Spec 002 (review finding P-4): the constraints also guard an UPDATE, not only an INSERT.</summary>
    [Theory]
    [InlineData(SaigonTech1, SaigonBay2, CrV, "ex_technician_no_overlap")]
    [InlineData(SaigonTech2, SaigonBay1, CrV, "ex_bay_no_overlap")]
    [InlineData(SaigonTech2, SaigonBay2, Camry, "ex_vehicle_no_overlap")]
    public async Task ReConfirmingACancelledAppointment_WhoseSlotWasTakenMeanwhile_IsRejected(
        string technician, string bay, string vehicle, string constraint)
    {
        await using var connection = await OpenAsync();
        await InsertAppointment(
            connection, SaigonTech1, SaigonBay1, Camry, "2027-01-12T02:00:00", "2027-01-12T03:00:00", status: "Cancelled");
        // Shares exactly one resource with the cancelled row, so only that constraint can object.
        await InsertAppointment(connection, technician, bay, vehicle, "2027-01-12T02:30:00", "2027-01-12T03:30:00");

        var error = await Violation(Execute(
            connection, "UPDATE appointments SET status = 'Confirmed', cancelled_at = NULL WHERE status = 'Cancelled'"));

        error.SqlState.ShouldBe("23P01");
        error.ConstraintName.ShouldBe(constraint);
    }

    [Fact]
    public async Task TechnicianOfAnotherDealership_IsRejectedByCompositeForeignKey()
    {
        await using var connection = await OpenAsync();

        var error = await Violation(InsertAppointment(
            connection, LondonTech, SaigonBay1, Camry, "2027-01-12T02:00:00", "2027-01-12T03:00:00"));

        error.SqlState.ShouldBe("23503");
        error.ConstraintName.ShouldBe("fk_appointments_technician_dealership");
    }

    [Fact]
    public async Task BayOfAnotherDealership_IsRejectedByCompositeForeignKey()
    {
        await using var connection = await OpenAsync();

        var error = await Violation(InsertAppointment(
            connection, SaigonTech1, LondonBay, Camry, "2027-01-12T02:00:00", "2027-01-12T03:00:00"));

        error.SqlState.ShouldBe("23503");
        error.ConstraintName.ShouldBe("fk_appointments_bay_dealership");
    }

    [Fact]
    public async Task VehicleOfAnotherCustomer_IsRejectedByCompositeForeignKey()
    {
        await using var connection = await OpenAsync();

        var error = await Violation(InsertAppointment(
            connection, SaigonTech1, SaigonBay1, Vf8, "2027-01-12T02:00:00", "2027-01-12T03:00:00", customer: Customer1));

        error.SqlState.ShouldBe("23503");
        error.ConstraintName.ShouldBe("fk_appointments_vehicle_customer");
    }

    [Fact]
    public async Task MatchingDealershipAndCustomer_IsAccepted()
    {
        await using var connection = await OpenAsync();

        (await InsertAppointment(
            connection, LondonTech, LondonBay, Vf8, "2027-01-12T09:00:00", "2027-01-12T10:00:00",
            dealership: London, customer: Customer2)).ShouldBe(1);
    }

    [Theory]
    [InlineData("'Pending'", "NULL", "2027-01-12T03:00:00")] // unknown status
    [InlineData("'Confirmed'", "NULL", "2027-01-12T02:00:00")] // zero-length interval
    [InlineData("'Confirmed'", "NULL", "2027-01-12T01:00:00")] // reversed interval
    [InlineData("'Confirmed'", "'2027-01-02T00:00:00Z'", "2027-01-12T03:00:00")] // confirmed but has cancelled_at
    [InlineData("'Cancelled'", "NULL", "2027-01-12T03:00:00")] // cancelled without cancelled_at
    public async Task InvalidAppointmentRow_IsRejectedByCheckConstraint(string status, string cancelledAt, string end)
    {
        await using var connection = await OpenAsync();

        var error = await Violation(Execute(connection, $"""
            INSERT INTO appointments (id, dealership_id, customer_id, vehicle_id, service_type_id, technician_id,
                                      service_bay_id, start_utc, end_utc, status, created_at, cancelled_at)
            VALUES ('{Guid.NewGuid()}', '{Saigon}', '{Customer1}', '{Camry}', '{OilChange}', '{SaigonTech1}',
                    '{SaigonBay1}', '2027-01-12T02:00:00Z', '{end}Z', {status}, '2027-01-01T00:00:00Z', {cancelledAt})
            """));

        error.SqlState.ShouldBe("23514");
    }

    [Fact]
    public async Task UnknownBayType_IsRejectedByCheckConstraint()
    {
        await using var connection = await OpenAsync();

        var error = await Violation(Execute(connection, $"""
            INSERT INTO service_bays (id, dealership_id, name, bay_type, is_active)
            VALUES ('{Guid.NewGuid()}', '{Saigon}', 'Hover bay', 'Hover', true)
            """));

        error.SqlState.ShouldBe("23514");
    }

    [Fact]
    public async Task ConfirmedPartialIndex_ForTheDayScanExists()
    {
        await using var connection = await OpenAsync();

        (await ScalarAsync(connection, """
            SELECT count(*) FROM pg_indexes
            WHERE indexname = 'ix_appointments_dealership_start_confirmed' AND indexdef LIKE '%Confirmed%'
            """)).ShouldBe(1);
    }

    [Fact]
    public async Task IdempotencyKeys_SameKeyForTheSameCustomer_IsRejectedButAnotherCustomerMayReuseIt()
    {
        await using var connection = await OpenAsync();
        string Insert(string customer) => $"""
            INSERT INTO idempotency_keys (customer_id, key, request_hash, created_at, expires_at)
            VALUES ('{customer}', 'k-1', 'h', '2027-01-01T00:00:00Z', '2027-01-02T00:00:00Z')
            """;
        await Execute(connection, Insert(Customer1));

        var duplicate = await Violation(Execute(connection, Insert(Customer1)));
        (await Execute(connection, Insert(Customer2))).ShouldBe(1);

        duplicate.SqlState.ShouldBe("23505");
        duplicate.ConstraintName.ShouldBe("pk_idempotency_keys");
    }

    [Theory]
    [InlineData("''", "NULL", "NULL")] // empty key
    [InlineData("'k'", "201", "NULL")] // status without body
    [InlineData("'k'", "NULL", "'{}'")] // body without status
    public async Task IdempotencyKeys_InvalidRow_IsRejectedByCheckConstraint(string key, string status, string body)
    {
        await using var connection = await OpenAsync();

        var error = await Violation(Execute(connection, $"""
            INSERT INTO idempotency_keys (customer_id, key, request_hash, status_code, response_body, created_at, expires_at)
            VALUES ('{Customer1}', {key}, 'h', {status}, {body}::jsonb, '2027-01-01T00:00:00Z', '2027-01-02T00:00:00Z')
            """));

        error.SqlState.ShouldBe("23514");
    }

    [Fact]
    public async Task IdempotencyKeys_UnknownCustomer_IsRejectedByForeignKey()
    {
        await using var connection = await OpenAsync();

        var error = await Violation(Execute(connection, $"""
            INSERT INTO idempotency_keys (customer_id, key, request_hash, created_at, expires_at)
            VALUES ('{Guid.NewGuid()}', 'k', 'h', '2027-01-01T00:00:00Z', '2027-01-02T00:00:00Z')
            """));

        error.SqlState.ShouldBe("23503");
    }

    /// <summary>Review finding H-15: the rules of the reference data hold in the database, not only in the seed.</summary>
    [Theory]
    [InlineData("ck_dealerships_hours", $"UPDATE dealerships SET close_time = open_time WHERE id = '{Saigon}'")]
    [InlineData("ck_service_types_duration", $"UPDATE service_types SET duration_minutes = 0 WHERE id = '{OilChange}'")]
    [InlineData("ck_service_types_bay_type", $"UPDATE service_types SET required_bay_type = 'Tyres' WHERE id = '{OilChange}'")]
    public async Task InvalidReferenceData_IsRejectedByCheckConstraint(string constraint, string update)
    {
        await using var connection = await OpenAsync();

        var error = await Violation(Execute(connection, update));

        error.SqlState.ShouldBe("23514");
        error.ConstraintName.ShouldBe(constraint);
    }

    [Fact]
    public async Task SecondVehicleWithTheSameVin_IsRejectedByUniqueConstraint()
    {
        await using var connection = await OpenAsync();

        var error = await Violation(Execute(connection, $"""
            INSERT INTO vehicles (id, customer_id, vin, make, model, year)
            SELECT '{Guid.NewGuid()}', '{Customer2}', vin, make, model, year FROM vehicles WHERE id = '{Camry}'
            """));

        error.SqlState.ShouldBe("23505");
        error.ConstraintName.ShouldBe("uq_vehicles_vin");
    }

    [Theory]
    [InlineData("ck_idempotency_keys_expiry", "k", "2027-01-01T00:00:00Z")] // expires the moment it is created
    [InlineData("ck_idempotency_keys_key_length", "x*129", "2027-01-02T00:00:00Z")]
    public async Task IdempotencyKeys_BadExpiryOrTooLongKey_IsRejectedByCheckConstraint(string constraint, string key, string expires)
    {
        await using var connection = await OpenAsync();
        key = key == "x*129" ? new string('x', 129) : key;

        var error = await Violation(Execute(connection, $"""
            INSERT INTO idempotency_keys (customer_id, key, request_hash, created_at, expires_at)
            VALUES ('{Customer1}', '{key}', 'h', '2027-01-01T00:00:00Z', '{expires}')
            """));

        error.SqlState.ShouldBe("23514");
        error.ConstraintName.ShouldBe(constraint);
    }

    [Fact]
    public async Task IdempotencyKeys_IndexForExpiredRowsExists()
    {
        await using var connection = await OpenAsync();

        (await ScalarAsync(connection, """
            SELECT count(*) FROM pg_indexes
            WHERE indexname = 'ix_idempotency_keys_expires_at' AND indexdef LIKE '%(expires_at)'
            """)).ShouldBe(1);
    }

    private static async Task<long> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
}
