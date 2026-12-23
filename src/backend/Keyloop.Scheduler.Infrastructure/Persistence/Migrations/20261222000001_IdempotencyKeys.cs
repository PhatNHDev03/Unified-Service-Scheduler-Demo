using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Keyloop.Scheduler.Infrastructure.Persistence.Migrations;

/// <summary>Adds the <c>idempotency_keys</c> table from <c>Schema/002_idempotency_keys.sql</c> (spec 005).</summary>
[DbContext(typeof(SchedulerDbContext))]
[Migration("20261222000001_IdempotencyKeys")]
public sealed class IdempotencyKeys : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        using var stream = typeof(IdempotencyKeys).Assembly
            .GetManifestResourceStream("Keyloop.Scheduler.Infrastructure.Persistence.Schema.002_idempotency_keys.sql")
            ?? throw new InvalidOperationException("Embedded schema script 002_idempotency_keys.sql was not found.");
        using var reader = new StreamReader(stream);

        migrationBuilder.Sql(reader.ReadToEnd());
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE IF EXISTS idempotency_keys;");
}
