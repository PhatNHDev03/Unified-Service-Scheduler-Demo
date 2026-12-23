using System.Text.Json.Nodes;
using Keyloop.Scheduler.Api.Contracts;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Keyloop.Scheduler.Api.OpenApi;

/// <summary>
/// The booking request is a record whose validation attributes sit on constructor parameters, which the generator does not
/// read as "required"; this filter states it, and documents the one property whose format is not obvious from its type.
/// </summary>
internal sealed class BookAppointmentRequestSchemaFilter : ISchemaFilter
{
    private static readonly string[] RequiredProperties = ["dealershipId", "customerId", "vehicleId", "serviceTypeId", "startUtc"];

    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (context.Type != typeof(BookAppointmentRequest) || schema is not OpenApiSchema request)
        {
            return;
        }

        request.Required ??= new HashSet<string>();
        foreach (var name in RequiredProperties)
        {
            request.Required.Add(name);
        }

        if (request.Properties is not null && request.Properties.TryGetValue("startUtc", out var property) && property is OpenApiSchema startUtc)
        {
            startUtc.Format = "date-time";
            startUtc.Pattern = @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})$";
            startUtc.Description =
                "UTC instant with an explicit designator: Z or an offset such as +07:00 (ISO 8601, seconds required, up to 7 fraction digits). "
                + "Must be on a 15-minute boundary in the dealership's time zone, in the future, and before 2100-01-01 UTC.";
            startUtc.Example = JsonValue.Create("2027-01-12T02:00:00Z");
        }
    }
}
