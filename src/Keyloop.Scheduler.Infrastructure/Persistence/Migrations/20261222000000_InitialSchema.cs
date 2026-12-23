using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Keyloop.Scheduler.Infrastructure.Persistence.Migrations;

/// <summary>
/// Creates the whole v1 schema from <c>Schema/001_initial.sql</c>. Hand-written (no generated model snapshot) because
/// exclusion constraints and composite foreign keys cannot be expressed in EF's model.
/// </summary>
[DbContext(typeof(SchedulerDbContext))]
[Migration("20261222000000_InitialSchema")]
public sealed class InitialSchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(InitialSchema).Assembly
            .GetManifestResourceStream("Keyloop.Scheduler.Infrastructure.Persistence.Schema.001_initial.sql")
            ?? throw new InvalidOperationException("Embedded schema script 001_initial.sql was not found.");
        using var reader = new StreamReader(stream);

        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS appointments, vehicles, customers, service_bays, technician_skills,
                technicians, service_types, skills, dealerships CASCADE;
            """);
    }
}
