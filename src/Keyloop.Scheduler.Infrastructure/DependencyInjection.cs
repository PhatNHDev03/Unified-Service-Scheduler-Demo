using Keyloop.Scheduler.Application.Abstractions;
using Keyloop.Scheduler.Application.Abstractions.Booking;
using Keyloop.Scheduler.Application.Abstractions.Repositories;
using Keyloop.Scheduler.Domain.Entities;
using Keyloop.Scheduler.Infrastructure.Mock;
using Keyloop.Scheduler.Infrastructure.Persistence;
using Keyloop.Scheduler.Infrastructure.Persistence.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Keyloop.Scheduler.Infrastructure;

public static class DependencyInjection
{
    /// <summary>PostgreSQL when a connection string is given, otherwise the in-memory store (no Docker needed).</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string? postgresConnectionString = null)
    {
        services.TryAddSingleton<IClock, SystemClock>();

        return string.IsNullOrWhiteSpace(postgresConnectionString)
            ? services.AddInMemoryStore()
            : services.AddPostgres(postgresConnectionString);
    }

    private static IServiceCollection AddInMemoryStore(this IServiceCollection services)
    {
        // Explicit factory: with two constructors, DI would otherwise pick the IEnumerable<Dealership> one and get an empty store.
        services.AddSingleton(new StoreDescription("in-memory (nothing is kept when the process stops)"));
        services.TryAddSingleton(_ => new InMemorySchedulerStore());
        services.AddScoped<IDealershipRepository, InMemoryDealershipRepository>();
        services.AddScoped<IReadRepository<Dealership, Guid>>(sp => sp.GetRequiredService<IDealershipRepository>());
        services.AddScoped<IReadRepository<ServiceType, Guid>, InMemoryServiceTypeRepository>();
        services.AddScoped<IReadRepository<Customer, Guid>, InMemoryCustomerRepository>();
        services.AddScoped<IVehicleRepository, InMemoryVehicleRepository>();
        services.AddScoped<ITechnicianRepository, InMemoryTechnicianRepository>();
        services.AddScoped<IServiceBayRepository, InMemoryServiceBayRepository>();
        services.AddScoped<IAppointmentRepository, InMemoryAppointmentRepository>();
        services.AddScoped<IAppointmentWriter, InMemoryAppointmentWriter>();
        services.AddScoped<IBookingSessionFactory, InMemoryBookingSessionFactory>();
        return services;
    }

    private static IServiceCollection AddPostgres(this IServiceCollection services, string connectionString)
    {
        // Forced off whatever the connection string says: PostgreSQL's error detail quotes row values (a VIN, an e-mail
        // address) and exceptions are logged in full (review finding 006-L5).
        connectionString = new NpgsqlConnectionStringBuilder(connectionString) { IncludeErrorDetail = false }.ConnectionString;

        services.AddDbContextFactory<SchedulerDbContext>(options => options
            .UseNpgsql(connectionString)
            // The migration is hand-written SQL, so there is no model snapshot to compare with.
            .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning)));
        services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<SchedulerDbContext>>().CreateDbContext());
        services.AddSingleton(_ => Describe(connectionString));
        services.AddScoped<DatabaseInitializer>();
        services.AddSingleton<IDatabaseProbe, PostgresDatabaseProbe>();
        services.AddSingleton<IStoreOutageDetector, PostgresOutageDetector>();

        services.AddScoped<IDealershipRepository, PostgresDealershipRepository>();
        services.AddScoped<IReadRepository<Dealership, Guid>>(sp => sp.GetRequiredService<IDealershipRepository>());
        services.AddScoped<IReadRepository<ServiceType, Guid>, PostgresServiceTypeRepository>();
        services.AddScoped<IReadRepository<Customer, Guid>, PostgresCustomerRepository>();
        services.AddScoped<IVehicleRepository, PostgresVehicleRepository>();
        services.AddScoped<ITechnicianRepository, PostgresTechnicianRepository>();
        services.AddScoped<IServiceBayRepository, PostgresServiceBayRepository>();
        services.AddScoped<IAppointmentRepository, PostgresAppointmentRepository>();
        services.AddScoped<IAppointmentWriter, PostgresAppointmentWriter>();
        services.AddSingleton<BookingDbContextFactory>();
        services.AddScoped<IBookingSessionFactory>(sp => new PostgresBookingSessionFactory(
            sp.GetRequiredService<BookingDbContextFactory>(), logger: sp.GetService<ILogger<PostgresBookingSession>>()));
        return services;
    }

    private static StoreDescription Describe(string connectionString)
    {
        var target = new NpgsqlConnectionStringBuilder(connectionString);
        return new StoreDescription($"PostgreSQL {target.Host}:{target.Port}/{target.Database}");
    }
}
