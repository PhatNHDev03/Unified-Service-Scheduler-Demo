using Keyloop.Scheduler.Application.Abstractions;
using Keyloop.Scheduler.Infrastructure;
using Keyloop.Scheduler.Infrastructure.Persistence;

namespace Keyloop.Scheduler.Api.Extensions;

public static partial class DatabaseInitializationExtensions
{
    /// <summary>
    /// Logs which store is in use. With PostgreSQL configured: apply the migration, and in Development also insert the demo
    /// data. With the in-memory store (no connection string) there is nothing else to do.
    /// </summary>
    public static async Task InitializeDatabaseAsync(this WebApplication app)
    {
        LogStoreSelected(app.Logger, app.Services.GetRequiredService<StoreDescription>().Name);

        if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString(ConnectionStringName)))
        {
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        var initializer = scope.ServiceProvider.GetRequiredService<DatabaseInitializer>();
        try
        {
            await initializer.InitializeAsync(seed: app.Environment.IsDevelopment());
        }
        catch (Exception exception) when (scope.ServiceProvider.GetRequiredService<IStoreOutageDetector>().IsStoreUnavailable(exception))
        {
            LogStoreUnreachable(app.Logger, exception);
            throw;
        }
    }

    public const string ConnectionStringName = "Scheduler";

    [LoggerMessage(EventId = 2000, EventName = "StoreSelected", Level = LogLevel.Information, Message = "StoreSelected: {Store}")]
    private static partial void LogStoreSelected(ILogger logger, string store);

    [LoggerMessage(
        EventId = 2001,
        EventName = "StoreUnreachableAtStartup",
        Level = LogLevel.Critical,
        Message = "StoreUnreachableAtStartup: the database did not answer. Start it with 'docker compose up -d --wait', or " +
            "run without one: dotnet run --project src/backend/Keyloop.Scheduler.Api --launch-profile http-inmemory")]
    private static partial void LogStoreUnreachable(ILogger logger, Exception exception);
}
