using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace EventPilot.Web;

public sealed class SwaggerAuthorizationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var metadata = context.ApiDescription.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any() || !metadata.OfType<IAuthorizeData>().Any()) return;
        if (context.ApiDescription.RelativePath?.StartsWith("api/workspaces/{workspaceId}", StringComparison.OrdinalIgnoreCase) == true)
            operation.Description = (operation.Description + " Requires membership of the workspace (404 otherwise); some operations need a higher workspace role (403 otherwise).").Trim();
        operation.Security = [new OpenApiSecurityRequirement {
            [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = []
        }];
    }
}
