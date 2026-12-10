using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Odin.AspNetCore.Antiforgery;

namespace Tests.Odin.AspNetCore.Antiforgery;

public class OdinAntiforgeryTokenEndpointTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task Default_endpoint_returns_a_token_for_header_and_form_submissions(bool submitAsForm)
    {
        const string cookieName = "Odin.Test.Antiforgery";
        const string protectedPath = "/protected";
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAntiforgery(options => options.Cookie.Name = cookieName);
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddAuthentication();
        builder.Services.AddAuthorization();

        await using WebApplication app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.User = new ClaimsPrincipal(
                new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "test-user")], "Test"));
            await next(context);
        });
        app.UseAuthorization();
        app.UseOdinAntiforgery();
        app.MapOdinAntiforgeryToken();
        app.MapPost(protectedPath, () => Results.NoContent())
            .WithMetadata(new RequireOdinAntiforgeryAttribute());
        await app.StartAsync(TestContext.CurrentContext.CancellationToken);

        using HttpClient client = app.GetTestClient();
        using HttpResponseMessage tokenResponse = await client.GetAsync("/antiforgery/token", TestContext.CurrentContext.CancellationToken);
        tokenResponse.EnsureSuccessStatusCode();
        using JsonDocument json = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync(TestContext.CurrentContext.CancellationToken));
        string? formFieldName = json.RootElement.GetProperty("formFieldName").GetString();
        string? requestToken = json.RootElement.GetProperty("requestToken").GetString();
        string cookie = tokenResponse.Headers.GetValues("Set-Cookie")
            .Single(value => value.StartsWith(cookieName + "=", StringComparison.Ordinal))
            .Split(';', 2)[0];

        Assert.That(formFieldName, Is.EqualTo("__RequestVerificationToken"));
        Assert.That(requestToken, Is.Not.Null.And.Not.Empty);
        Assert.That(cookie.Length, Is.GreaterThan(cookieName.Length + 1));

        using (HttpRequestMessage missingTokenRequest = new(HttpMethod.Post, protectedPath))
        {
            missingTokenRequest.Headers.Add("Cookie", cookie);
            using HttpResponseMessage missingTokenResponse = await client.SendAsync(missingTokenRequest, TestContext.CurrentContext.CancellationToken);
            Assert.That(missingTokenResponse.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        using HttpRequestMessage protectedRequest = new(HttpMethod.Post, protectedPath);
        protectedRequest.Headers.Add("Cookie", cookie);
        if (submitAsForm)
        {
            protectedRequest.Content = new FormUrlEncodedContent(
                new Dictionary<string, string> { [formFieldName!] = requestToken! });
        }
        else
        {
            protectedRequest.Headers.Add("RequestVerificationToken", requestToken);
        }

        using HttpResponseMessage protectedResponse = await client.SendAsync(protectedRequest, TestContext.CurrentContext.CancellationToken);

        Assert.That(protectedResponse.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
    }
}
