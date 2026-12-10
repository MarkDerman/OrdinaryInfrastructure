using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Odin.AspNetCore.Antiforgery;

/// <summary>Validates antiforgery tokens for state-changing requests to protected endpoints.</summary>
public sealed class OdinAntiforgeryMiddleware(
    RequestDelegate next,
    IAntiforgery antiforgery,
    IOptions<OdinAntiforgeryOptions> configuredOptions)
{
    private readonly OdinAntiforgeryOptions options = configuredOptions.Value;

    /// <summary>Validates the request when its endpoint requires antiforgery protection.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        if (!AntiforgeryHttpMethods.RequiresValidation(context.Request.Method) || !IsProtectedEndpoint(context))
        {
            await next(context);
            return;
        }

        if (options.RequireAuthenticatedUser && !context.User.Identities.Any(identity => identity.IsAuthenticated))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        try
        {
            await antiforgery.ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        await next(context);
    }

    private bool IsProtectedEndpoint(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<RequireOdinAntiforgeryAttribute>() is not null ||
        options.PathPrefixes.Any(path => context.Request.Path.StartsWithSegments(path)) ||
        options.Paths.Any(path => context.Request.Path == path);
}
