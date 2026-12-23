using Keyloop.Scheduler.Api.ErrorHandling;
using Keyloop.Scheduler.Api.Extensions;
using Keyloop.Scheduler.Api.OpenApi;
using Keyloop.Scheduler.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// A breach throws BadHttpRequestException(413) on the first read of the body; UnhandledExceptionHandler answers it (spec 010).
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = RequestLimits.MaxBodyBytes);

builder.Services.AddControllers();
builder.Services.AddSchedulerErrorHandling();
builder.Services.AddOpenApi();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new() { Title = "Keyloop Scheduler", Version = "v1" });
    options.SchemaFilter<BookAppointmentRequestSchemaFilter>();
    options.OperationFilter<CreatedLocationHeaderOperationFilter>();
    options.OperationFilter<RetryAfterHeaderOperationFilter>();
});
builder.Services.AddApplicationServices();

// ConnectionStrings:Scheduler present -> PostgreSQL (the default launch profiles set it); absent or empty -> in-memory store
// (launch profile http-inmemory; no Docker needed, nothing survives a restart).
var connectionString = builder.Configuration.GetConnectionString(DatabaseInitializationExtensions.ConnectionStringName);
builder.Services.AddInfrastructure(connectionString);

// Spec 006: logs are JSON on stdout (appsettings.json), plus OpenTelemetry and health checks.
builder.Services.AddSchedulerTelemetry(builder.Configuration, builder.Environment);
builder.Services.AddSchedulerHealth(usesDatabase: !string.IsNullOrWhiteSpace(connectionString));

var app = builder.Build();

// First, so it wraps everything below: exceptions are caught by the exception handler and the bodiless 404/405 that routing
// produces (status codes, not exceptions) get a body from the status-code pages (spec 010).
app.UseSchedulerErrorHandling();

await app.InitializeDatabaseAsync();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/swagger/v1/swagger.json", "Keyloop Scheduler v1"));
}

// Health probes come over plain HTTP from the orchestrator: a redirect would fail them (spec 006).
app.UseWhen(
    context => !context.Request.Path.StartsWithSegments("/health"),
    branch => branch.UseHttpsRedirection());

app.UseDemoUi();

app.UseAuthorization();

app.MapControllers();
app.MapSchedulerHealth();

app.Run();

public partial class Program;
