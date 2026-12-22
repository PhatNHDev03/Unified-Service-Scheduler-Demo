using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Keyloop.Scheduler.Infrastructure.Persistence;

/// <summary>
/// EF Core mapping for the row classes. The schema itself (constraints, composite keys) lives in
/// <c>Schema/001_initial.sql</c>; this class only tells EF which table and column each property uses.
/// </summary>
public sealed class SchedulerDbContext : DbContext
{
    public SchedulerDbContext(DbContextOptions<SchedulerDbContext> options)
        : base(options)
    {
    }

    public DbSet<DealershipRow> Dealerships => Set<DealershipRow>();

    public DbSet<SkillRow> Skills => Set<SkillRow>();

    public DbSet<ServiceTypeRow> ServiceTypes => Set<ServiceTypeRow>();

    public DbSet<TechnicianRow> Technicians => Set<TechnicianRow>();

    public DbSet<TechnicianSkillRow> TechnicianSkills => Set<TechnicianSkillRow>();

    public DbSet<ServiceBayRow> ServiceBays => Set<ServiceBayRow>();

    public DbSet<CustomerRow> Customers => Set<CustomerRow>();

    public DbSet<VehicleRow> Vehicles => Set<VehicleRow>();

    public DbSet<AppointmentRow> Appointments => Set<AppointmentRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DealershipRow>().ToTable("dealerships");
        modelBuilder.Entity<SkillRow>().ToTable("skills");
        modelBuilder.Entity<ServiceTypeRow>().ToTable("service_types");
        modelBuilder.Entity<ServiceBayRow>().ToTable("service_bays");
        modelBuilder.Entity<CustomerRow>().ToTable("customers");
        modelBuilder.Entity<VehicleRow>().ToTable("vehicles");
        modelBuilder.Entity<AppointmentRow>().ToTable("appointments");
        modelBuilder.Entity<TechnicianRow>().ToTable("technicians");

        modelBuilder.Entity<TechnicianSkillRow>(b =>
        {
            b.ToTable("technician_skills");
            b.HasKey(x => new { x.TechnicianId, x.SkillId });
        });

        modelBuilder.Entity<TechnicianRow>()
            .HasMany(t => t.Skills)
            .WithOne()
            .HasForeignKey(s => s.TechnicianId);

        // Property names are PascalCase, columns are snake_case: StartUtc -> start_utc.
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(e => e.GetProperties()))
        {
            property.SetColumnName(ToSnakeCase(property.Name));
        }
    }

    private static string ToSnakeCase(string name)
    {
        var builder = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(name[i]));
        }

        return builder.ToString();
    }
}
