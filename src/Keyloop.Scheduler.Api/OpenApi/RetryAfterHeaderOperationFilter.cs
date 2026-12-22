using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Keyloop.Scheduler.Api.OpenApi;

/// <summary>Documents the <c>Retry-After</c> header of every <c>503</c> (spec 010).</summary>
internal sealed class RetryAfterHeaderOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (operation.Responses is null || !operation.Responses.TryGetValue("503", out var unavailable) || unavailable is not OpenApiResponse response)
        {
            return;
        }

        response.Headers ??= new Dictionary<string, IOpenApiHeader>();
        response.Headers["Retry-After"] = new OpenApiHeader
        {
            Description = "Seconds to wait before sending the request again.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.Integer },
        };
    }
}
