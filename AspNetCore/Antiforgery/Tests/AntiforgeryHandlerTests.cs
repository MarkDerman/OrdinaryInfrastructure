using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Odin.AspNetCore.Antiforgery;

namespace Tests.Odin.AspNetCore.Antiforgery;

public class AntiforgeryHandlerTests
{
    private const string TokenHeader = "RequestVerificationToken";
    private const string WritePath = "/portal/payment";

    [TestCase(false, "/antiforgery/token")]
    [TestCase(true, "/custom/token")]
    public async Task Each_patch_fetches_and_sends_a_fresh_antiforgery_token(
        bool useAbsoluteTokenEndpoint, string expectedTokenPath)
    {
        List<(string Method, string? Path, string Token)> requests = new();
        int tokenRequests = 0;
        await using WebApplication server = await StartServer(async context =>
        {
            requests.Add((context.Request.Method, context.Request.Path.Value, context.Request.Headers[TokenHeader].ToString()));
            if (HttpMethods.IsGet(context.Request.Method))
            {
                await context.Response.WriteAsJsonAsync(new { requestToken = $"token-{++tokenRequests}" });
            }
            else
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
            }
        });
        Uri serverOrigin = new(server.Urls.Single());
        OdinAntiforgeryClientOptions options = useAbsoluteTokenEndpoint
            ? new OdinAntiforgeryClientOptions { TokenEndpoint = new Uri(serverOrigin, expectedTokenPath).AbsoluteUri }
            : new OdinAntiforgeryClientOptions { ServerBaseAddress = new Uri(serverOrigin, "/portal/") };
        using HttpClient client = CreateClient(server, options);

        using HttpResponseMessage firstResponse = await client.PatchAsync(WritePath, null, TestContext.CurrentContext.CancellationToken);
        using HttpResponseMessage secondResponse = await client.PatchAsync(WritePath, null, TestContext.CurrentContext.CancellationToken);

        Assert.That(requests, Is.EqualTo(new (string, string?, string)[]
        {
            ("GET", expectedTokenPath, ""),
            ("PATCH", WritePath, "token-1"),
            ("GET", expectedTokenPath, ""),
            ("PATCH", WritePath, "token-2")
        }));
    }

    [Test]
    public async Task Rejected_write_is_returned_to_the_caller_without_a_retry()
    {
        List<string> methods = new();
        await using WebApplication server = await StartServer(async context =>
        {
            methods.Add(context.Request.Method);
            if (HttpMethods.IsGet(context.Request.Method))
            {
                await context.Response.WriteAsJsonAsync(new { requestToken = "test-token" });
            }
            else
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
            }
        });
        using HttpClient client = CreateClient(server);

        using HttpResponseMessage response = await client.PostAsync(WritePath, null, TestContext.CurrentContext.CancellationToken);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(methods, Is.EqualTo(new[] { "GET", "POST" }));
    }

    [Test]
    public async Task Cross_origin_write_is_rejected_before_fetching_or_sending_a_token()
    {
        int issuerRequests = 0;
        int otherRequests = 0;
        await using WebApplication issuer = await StartServer(context =>
        {
            Interlocked.Increment(ref issuerRequests);
            return context.Response.WriteAsJsonAsync(new { requestToken = "test-token" });
        });
        await using WebApplication other = await StartServer(context =>
        {
            Interlocked.Increment(ref otherRequests);
            return Task.CompletedTask;
        });
        using HttpClient client = CreateClient(issuer);
        Uri otherDestination = new(new Uri(other.Urls.Single()), WritePath);

        await Assert.ThatAsync(async () =>
        {
            using HttpResponseMessage response = await client.PostAsync(otherDestination, null, TestContext.CurrentContext.CancellationToken);
        }, Throws.TypeOf<InvalidOperationException>().With.Message.Contains("same origin"));
        Assert.That(issuerRequests, Is.EqualTo(0));
        Assert.That(otherRequests, Is.EqualTo(0));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task A_redirect_from_the_issuer_is_never_followed(bool redirectTokenFetch)
    {
        int otherRequests = 0;
        await using WebApplication other = await StartServer(context =>
        {
            Interlocked.Increment(ref otherRequests);
            return Task.CompletedTask;
        });
        Uri redirectDestination = new(new Uri(other.Urls.Single()), WritePath);
        List<(string Method, string Token)> issuerRequests = new();
        await using WebApplication issuer = await StartServer(async context =>
        {
            bool isTokenFetch = HttpMethods.IsGet(context.Request.Method);
            issuerRequests.Add((context.Request.Method, context.Request.Headers[TokenHeader].ToString()));
            if (isTokenFetch == redirectTokenFetch)
            {
                context.Response.StatusCode = StatusCodes.Status307TemporaryRedirect;
                context.Response.Headers.Location = redirectDestination.AbsoluteUri;
            }
            else
            {
                await context.Response.WriteAsJsonAsync(new { requestToken = "test-token" });
            }
        });
        using HttpClient client = CreateClient(issuer);

        using HttpResponseMessage response = await client.PostAsync(WritePath, null, TestContext.CurrentContext.CancellationToken);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.TemporaryRedirect));
        Assert.That(issuerRequests, Is.EqualTo(redirectTokenFetch
            ? new[] { ("GET", "") }
            : new[] { ("GET", ""), ("POST", "test-token") }));
        Assert.That(otherRequests, Is.EqualTo(0));
    }

    [Test]
    public async Task Named_client_shares_write_credentials_and_preserves_outer_handlers()
    {
        List<(string Method, string? Path, string Authorization, string Cookie, string Token)> requests = new();
        await using WebApplication server = await StartServer(async context =>
        {
            requests.Add((context.Request.Method, context.Request.Path.Value,
                context.Request.Headers.Authorization.ToString(), context.Request.Headers.Cookie.ToString(),
                context.Request.Headers[TokenHeader].ToString()));
            if (HttpMethods.IsGet(context.Request.Method))
            {
                await context.Response.WriteAsJsonAsync(new { requestToken = "test-token" });
            }
            else
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
            }
        });
        int observedResponses = 0;
        ServiceCollection services = new();
        services.AddOdinAntiforgeryClient("portal", new Uri(server.Urls.Single()))
            .ConfigureHttpClient(client => client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Test", "default-credential"))
            .AddHttpMessageHandler(() => new ResponseObserver(() => observedResponses++));
        using ServiceProvider provider = services.BuildServiceProvider();
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("portal");
        using HttpRequestMessage request = new(new HttpMethod("CUSTOM"), WritePath);
        request.Headers.Add("Cookie", "Session=test-session");

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.CurrentContext.CancellationToken);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(observedResponses, Is.EqualTo(1));
        Assert.That(requests, Is.EqualTo(new (string, string?, string, string, string)[]
        {
            ("GET", "/antiforgery/token", "Test default-credential", "Session=test-session", ""),
            ("CUSTOM", WritePath, "Test default-credential", "Session=test-session", "test-token")
        }));
    }

    [Test]
    public async Task Pooled_native_client_does_not_reuse_cookies_from_another_client()
    {
        const string cookieName = "OdinTestSession";
        await using WebApplication server = await StartServer(async context =>
        {
            if (context.Request.Path == "/set-cookie")
            {
                context.Response.Cookies.Append(cookieName, "first-session");
                return;
            }

            await context.Response.WriteAsync(context.Request.Cookies[cookieName] ?? "no-cookie");
        });
        ServiceCollection services = new();
        services.AddOdinAntiforgeryClient("portal", new Uri(server.Urls.Single()));
        using ServiceProvider provider = services.BuildServiceProvider();
        IHttpClientFactory factory = provider.GetRequiredService<IHttpClientFactory>();
        using (HttpClient first = factory.CreateClient("portal"))
        using (HttpResponseMessage response = await first.GetAsync("/set-cookie", TestContext.CurrentContext.CancellationToken))
        {
            response.EnsureSuccessStatusCode();
            Assert.That(response.Headers.Contains("Set-Cookie"), Is.True);
        }

        using HttpClient second = factory.CreateClient("portal");

        Assert.That(await second.GetStringAsync("/check-cookie", TestContext.CurrentContext.CancellationToken), Is.EqualTo("no-cookie"));
    }

    [Test]
    public async Task Native_session_clients_keep_their_sign_in_and_antiforgery_cookies_separate()
    {
        const string sessionCookie = "OdinTestSession";
        const string antiforgeryCookie = "OdinTestAntiforgery";
        await using WebApplication server = await StartServer(async context =>
        {
            if (context.Request.Path.StartsWithSegments("/sign-in", out PathString sessionPath))
            {
                context.Response.Cookies.Append(sessionCookie, sessionPath.Value!.TrimStart('/'));
                return;
            }

            string? session = context.Request.Cookies[sessionCookie];
            if (session is null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            if (context.Request.Path == "/antiforgery/token")
            {
                context.Response.Cookies.Append(antiforgeryCookie, session);
                await context.Response.WriteAsJsonAsync(new { requestToken = $"token-{session}" });
                return;
            }

            if (context.Request.Cookies[antiforgeryCookie] != session ||
                context.Request.Headers[TokenHeader] != $"token-{session}")
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            await context.Response.WriteAsync(session);
        });
        Uri origin = new(server.Urls.Single());
        using HttpClient first = OdinAntiforgeryHttpClientExtensions.CreateOdinAntiforgerySessionClient(origin);
        using HttpClient second = OdinAntiforgeryHttpClientExtensions.CreateOdinAntiforgerySessionClient(origin);
        using HttpResponseMessage firstSignIn = await first.GetAsync("/sign-in/first", TestContext.CurrentContext.CancellationToken);
        using HttpResponseMessage secondSignIn = await second.GetAsync("/sign-in/second", TestContext.CurrentContext.CancellationToken);
        firstSignIn.EnsureSuccessStatusCode();
        secondSignIn.EnsureSuccessStatusCode();

        using HttpResponseMessage firstWrite = await first.PostAsync(WritePath, null, TestContext.CurrentContext.CancellationToken);
        using HttpResponseMessage secondWrite = await second.PostAsync(WritePath, null, TestContext.CurrentContext.CancellationToken);

        firstWrite.EnsureSuccessStatusCode();
        secondWrite.EnsureSuccessStatusCode();
        Assert.That(await firstWrite.Content.ReadAsStringAsync(TestContext.CurrentContext.CancellationToken), Is.EqualTo("first"));
        Assert.That(await secondWrite.Content.ReadAsStringAsync(TestContext.CurrentContext.CancellationToken), Is.EqualTo("second"));
    }

    [Test]
    public async Task Failed_token_fetch_reaches_outer_response_handler_without_sending_the_write()
    {
        List<string> methods = new();
        await using WebApplication server = await StartServer(context =>
        {
            methods.Add(context.Request.Method);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        });
        int observedResponses = 0;
        ServiceCollection services = new();
        services.AddOdinAntiforgeryClient("portal", new Uri(server.Urls.Single()))
            .AddHttpMessageHandler(() => new ResponseObserver(() => observedResponses++));
        using ServiceProvider provider = services.BuildServiceProvider();
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("portal");

        using HttpResponseMessage response = await client.PostAsync(WritePath, null, TestContext.CurrentContext.CancellationToken);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(observedResponses, Is.EqualTo(1));
        Assert.That(methods, Is.EqualTo(new[] { "GET" }));
    }

    [Test]
    public async Task Browser_request_options_disable_redirects_and_keep_credentials_on_both_requests()
    {
        HttpRequestOptionsKey<IDictionary<string, object>> fetchOptionsKey = new("WebAssemblyFetchOptions");
        IDictionary<string, object>? tokenOptions = null;
        await using WebApplication server = await StartServer(context =>
            context.Response.WriteAsJsonAsync(new { requestToken = "test-token" }));
        Uri origin = new(server.Urls.Single());
        SocketsHttpHandler transport = new()
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectCallback = async (context, cancellationToken) =>
            {
                if (context.InitialRequestMessage.Method == HttpMethod.Get)
                {
                    context.InitialRequestMessage.Options.TryGetValue(fetchOptionsKey, out tokenOptions);
                }

                Socket socket = new(SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };
        using HttpClient client = new HttpClient(new AntiforgeryHandler(new OdinAntiforgeryClientOptions { ServerBaseAddress = origin })
        {
            InnerHandler = transport
        }) { BaseAddress = origin };
        using HttpRequestMessage request = new(HttpMethod.Post, WritePath);
        Dictionary<string, object> callerOptions = new() { ["redirect"] = "follow", ["credentials"] = "include" };
        request.Options.Set(fetchOptionsKey, callerOptions);

        using HttpResponseMessage response = await client.SendAsync(request, TestContext.CurrentContext.CancellationToken);

        Assert.That(response.IsSuccessStatusCode, Is.True);
        Assert.That(request.Options.TryGetValue(fetchOptionsKey, out IDictionary<string, object>? writeOptions), Is.True);
        Assert.That(writeOptions!["redirect"], Is.EqualTo("manual"));
        Assert.That(writeOptions["credentials"], Is.EqualTo("include"));
        Assert.That(tokenOptions, Is.EqualTo(new Dictionary<string, object>
        {
            ["redirect"] = "manual",
            ["credentials"] = "include"
        }));
        Assert.That(callerOptions["redirect"], Is.EqualTo("follow"));
    }

    [Test]
    public async Task A_transport_that_follows_redirects_is_rejected_before_sending()
    {
        OdinAntiforgeryClientOptions options = new OdinAntiforgeryClientOptions { ServerBaseAddress = new Uri("https://payments.example/") };
        using AntiforgeryHandler handler = new(options) { InnerHandler = new HttpClientHandler() };
        using HttpClient client = new HttpClient(handler, disposeHandler: false) { BaseAddress = options.ServerBaseAddress };

        await Assert.ThatAsync(async () =>
        {
            using HttpResponseMessage response = await client.PostAsync(WritePath, null, TestContext.CurrentContext.CancellationToken);
        }, Throws.TypeOf<InvalidOperationException>().With.Message.Contains("AllowAutoRedirect set to false"));
    }

    private static HttpClient CreateClient(WebApplication app, OdinAntiforgeryClientOptions? options = null)
    {
        Uri origin = new(app.Urls.Single());
        AntiforgeryHandler handler = new(options ?? new OdinAntiforgeryClientOptions { ServerBaseAddress = origin })
        {
            InnerHandler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }
        };
        return new HttpClient(handler) { BaseAddress = origin };
    }

    private static async Task<WebApplication> StartServer(RequestDelegate handleRequest)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        WebApplication app = builder.Build();
        app.Run(handleRequest);
        await app.StartAsync(TestContext.CurrentContext.CancellationToken);
        return app;
    }

    private sealed class ResponseObserver(Action observe) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
            observe();
            return response;
        }
    }
}
