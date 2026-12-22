using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Keyloop.Scheduler.Api.OpenApi;

/// <summary>Documents the <c>Location</c> header of every <c>201 Created</c> (the new appointment's URL).</summary>
internal sealed class CreatedLocationHeaderOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (operation.Responses is null || !operation.Responses.TryGetValue("201", out var created) || created is not OpenApiResponse response)
        {
            return;
        }

        response.Headers ??= new Dictionary<string, IOpenApiHeader>();
        response.Headers["Location"] = new OpenApiHeader
        {
            Description = "URL of the created appointment, for example /v1/appointments/{id}.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri-reference" },
        };
    }
}
