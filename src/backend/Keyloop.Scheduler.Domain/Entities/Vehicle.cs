using Keyloop.Scheduler.Domain.Common;

namespace Keyloop.Scheduler.Domain.Entities;

public sealed class Vehicle : Entity<Guid>
{
    private const int VinLength = 17;
    private const int MinYear = 1900;

    public Vehicle(Guid id, Guid customerId, string vin, string make, string model, int year)
    {
        var normalisedVin = Guard.NotBlank(vin, nameof(vin)).ToUpperInvariant();
        if (normalisedVin.Length != VinLength)
        {
            throw new ArgumentException($"Vin must be exactly {VinLength} characters.", nameof(vin));
        }

        if (year < MinYear)
        {
            throw new ArgumentException($"Year must be {MinYear} or later.", nameof(year));
        }

        Id = Guard.NotEmpty(id, nameof(id));
        CustomerId = Guard.NotEmpty(customerId, nameof(customerId));
        Vin = normalisedVin;
        Make = Guard.NotBlank(make, nameof(make));
        Model = Guard.NotBlank(model, nameof(model));
        Year = year;
    }

    public Guid CustomerId { get; }

    public string Vin { get; }

    public string Make { get; }

    public string Model { get; }

    public int Year { get; }
}
