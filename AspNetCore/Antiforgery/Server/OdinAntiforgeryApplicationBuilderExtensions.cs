using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Odin.AspNetCore.Antiforgery;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Registers Odin antiforgery middleware and token endpoints.</summary>
public static class OdinAntiforgeryApplicationBuilderExtensions
{
    /// <summary>Registers validation after the host has applied authentication and authorization.</summary>
    public static IApplicationBuilder UseOdinAntiforgery(this IApplicationBuilder app)
    {
        return app.UseMiddleware<OdinAntiforgeryMiddleware>();
    }

    /// <summary>Maps the token endpoint for a host that has registered ASP.NET Core antiforgery services.</summary>
    public static RouteHandlerBuilder MapOdinAntiforgeryToken(this IEndpointRouteBuilder endpoints)
    {
        OdinAntiforgeryOptions options = endpoints.ServiceProvider.GetRequiredService<IOptions<OdinAntiforgeryOptions>>().Value;
        RouteHandlerBuilder endpoint = endpoints.MapGet(options.TokenEndpoint, (HttpContext context, IAntiforgery antiforgery) =>
        {
            AntiforgeryTokenSet tokens = antiforgery.GetAndStoreTokens(context);
            return Results.Json(new { formFieldName = tokens.FormFieldName, requestToken = tokens.RequestToken });
        });

        if (options.RequireAuthenticatedUser)
        {
            endpoint.RequireAuthorization();
        }

        return endpoint;
    }
}
