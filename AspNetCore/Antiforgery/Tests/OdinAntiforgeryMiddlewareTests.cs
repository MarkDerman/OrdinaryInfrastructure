using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Moq;
using Odin.AspNetCore.Antiforgery;

namespace Tests.Odin.AspNetCore.Antiforgery;

public class OdinAntiforgeryMiddlewareTests
{
    [TestCase("POST", "/portal/payment", true)]
    [TestCase("POST", "/api/payment", false)]
    [TestCase("PATCH", "/portal/payment", true)]
    [TestCase("PATCH", "/api/payment", false)]
    [TestCase("CUSTOM", "/portal/payment", true)]
    [TestCase("HEAD", "/portal/payment", false)]
    public async Task Bearer_header_does_not_override_configured_route_validation(
        string method, string path, bool shouldValidate)
    {
        DefaultHttpContext context = new();
        context.User = new ClaimsPrincipal(new ClaimsIdentity("Cookies"));
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.Headers.Authorization = "Bearer test-value";

        Mock<IAntiforgery> antiforgery = new();
        antiforgery.Setup(service => service.ValidateRequestAsync(context)).Returns(Task.CompletedTask);
        IOptions<OdinAntiforgeryOptions> options = Options.Create(new OdinAntiforgeryOptions { Paths = ["/portal/payment"] });
        OdinAntiforgeryMiddleware middleware = new(_ => Task.CompletedTask, antiforgery.Object, options);

        await middleware.InvokeAsync(context);

        antiforgery.Verify(service => service.ValidateRequestAsync(context), shouldValidate ? Times.Once() : Times.Never());
    }

    [Test]
    public async Task Protected_write_without_an_authenticated_principal_stops_before_the_next_middleware()
    {
        DefaultHttpContext context = new();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/portal/payment";
        Mock<IAntiforgery> antiforgery = new(MockBehavior.Strict);
        IOptions<OdinAntiforgeryOptions> options = Options.Create(new OdinAntiforgeryOptions { Paths = ["/portal/payment"] });
        OdinAntiforgeryMiddleware middleware = new(
            _ => throw new InvalidOperationException("The request reached the next middleware."),
            antiforgery.Object,
            options);

        await middleware.InvokeAsync(context);

        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status401Unauthorized));
    }

    [Test]
    public async Task Protected_patch_stops_when_token_validation_fails()
    {
        DefaultHttpContext context = new();
        context.User = new ClaimsPrincipal(new ClaimsIdentity("Cookies"));
        context.Request.Method = HttpMethods.Patch;
        context.Request.Path = "/portal/payment";

        Mock<IAntiforgery> antiforgery = new();
        antiforgery.Setup(service => service.ValidateRequestAsync(context))
            .ThrowsAsync(new AntiforgeryValidationException("Invalid token"));
        IOptions<OdinAntiforgeryOptions> options = Options.Create(new OdinAntiforgeryOptions { Paths = ["/portal/payment"] });
        OdinAntiforgeryMiddleware middleware = new(
            _ => throw new InvalidOperationException("The request reached the next middleware."),
            antiforgery.Object,
            options);

        await middleware.InvokeAsync(context);

        Assert.That(context.Response.StatusCode, Is.EqualTo(StatusCodes.Status400BadRequest));
    }
}
