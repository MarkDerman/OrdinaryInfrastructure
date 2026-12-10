using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Odin.AspNetCore.Antiforgery;

/// <summary>
/// Adds antiforgery tokens using a direct HTTP transport with automatic redirects disabled.
/// </summary>
public sealed class AntiforgeryHandler : DelegatingHandler
{
    // The .NET browser transport applies these options after its handler defaults.
    private static readonly HttpRequestOptionsKey<IDictionary<string, object>> BrowserFetchOptions =
        new("WebAssemblyFetchOptions");

    private readonly OdinAntiforgeryClientOptions options;
    private readonly SemaphoreSlim requestLock = new(1, 1);

    /// <summary>Creates a handler using the supplied client options.</summary>
    public AntiforgeryHandler(OdinAntiforgeryClientOptions options)
    {
        this.options = options;
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Remove(options.RequestTokenHeader);
        if (!AntiforgeryHttpMethods.RequiresValidation(request.Method.Method))
        {
            return await base.SendAsync(request, cancellationToken);
        }

        Uri tokenEndpoint = ResolveTokenEndpoint();
        if (request.RequestUri is not { IsAbsoluteUri: true } destination || !HasSameOrigin(destination, tokenEndpoint))
        {
            throw new InvalidOperationException("A protected request must target the same origin as the antiforgery token endpoint.");
        }

        if (request.Headers.Host is { } host && !string.Equals(host, tokenEndpoint.Authority, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The Host header must match the antiforgery token endpoint.");
        }

        EnsureRedirectsAreDisabled();

        // Keep the token fetch and write together when they share the same cookie jar.
        await requestLock.WaitAsync(cancellationToken);
        try
        {
            using HttpRequestMessage tokenRequest = CreateTokenRequest(tokenEndpoint, request);
            HttpResponseMessage tokenResponse = await base.SendAsync(tokenRequest, cancellationToken);
            if (!tokenResponse.IsSuccessStatusCode)
            {
                tokenResponse.RequestMessage = request;
                return tokenResponse;
            }

            using (tokenResponse)
            {
                string requestToken = await ReadRequestToken(tokenResponse, cancellationToken);
                request.Headers.TryAddWithoutValidation(options.RequestTokenHeader, requestToken);
            }

            return await base.SendAsync(request, cancellationToken);
        }
        finally
        {
            requestLock.Release();
        }
    }

    private static HttpRequestMessage CreateTokenRequest(Uri tokenEndpoint, HttpRequestMessage writeRequest)
    {
        HttpRequestMessage tokenRequest = new(HttpMethod.Get, tokenEndpoint);
        tokenRequest.Headers.Authorization = writeRequest.Headers.Authorization;
        if (writeRequest.Headers.TryGetValues("Cookie", out IEnumerable<string>? cookies))
        {
            tokenRequest.Headers.TryAddWithoutValidation("Cookie", cookies);
        }

        PreventBrowserRedirects(writeRequest, tokenRequest);
        return tokenRequest;
    }

    private static void PreventBrowserRedirects(HttpRequestMessage writeRequest, HttpRequestMessage tokenRequest)
    {
        if (!writeRequest.Options.TryGetValue(BrowserFetchOptions, out IDictionary<string, object>? existing) && !OperatingSystem.IsBrowser())
        {
            return;
        }

        Dictionary<string, object> writeOptions = existing is null ? new Dictionary<string, object>() : new Dictionary<string, object>(existing);
        writeOptions["redirect"] = "manual";
        writeRequest.Options.Set(BrowserFetchOptions, writeOptions);

        Dictionary<string, object> tokenOptions = new() { ["redirect"] = "manual" };
        if (writeOptions.TryGetValue("credentials", out object? credentials))
        {
            tokenOptions["credentials"] = credentials;
        }

        tokenRequest.Options.Set(BrowserFetchOptions, tokenOptions);
    }

    private static async Task<string> ReadRequestToken(HttpResponseMessage tokenResponse, CancellationToken cancellationToken)
    {
        AntiforgeryTokenResponse? token = await tokenResponse.Content.ReadFromJsonAsync<AntiforgeryTokenResponse>(cancellationToken);
        if (string.IsNullOrWhiteSpace(token?.RequestToken))
        {
            throw new InvalidOperationException("The antiforgery endpoint returned an empty request token.");
        }

        return token.RequestToken;
    }

    private Uri ResolveTokenEndpoint()
    {
        if (!Uri.TryCreate(options.TokenEndpoint, UriKind.RelativeOrAbsolute, out Uri? endpoint))
        {
            throw new InvalidOperationException("The antiforgery token endpoint is not a valid URI.");
        }

        if (!endpoint.IsAbsoluteUri)
        {
            if (options.ServerBaseAddress is not { IsAbsoluteUri: true } baseAddress)
            {
                throw new InvalidOperationException("Set ServerBaseAddress to an absolute URI when the antiforgery token endpoint is a relative path.");
            }

            endpoint = new Uri(baseAddress, endpoint);
        }

        if (endpoint.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException("The antiforgery token endpoint must use HTTP or HTTPS.");
        }

        if (options.ServerBaseAddress is { } server &&
            (!server.IsAbsoluteUri || !HasSameOrigin(server, endpoint)))
        {
            throw new InvalidOperationException("The antiforgery token endpoint must target the configured server origin.");
        }

        return endpoint;
    }

    private void EnsureRedirectsAreDisabled()
    {
        // A downstream redirect could forward the custom token header without re-entering this handler.
        bool redirectsDisabled = InnerHandler switch
        {
            HttpClientHandler { AllowAutoRedirect: false } handler => handler.GetType() == typeof(HttpClientHandler),
            SocketsHttpHandler { AllowAutoRedirect: false } => true,
            _ => false
        };

        if (!redirectsDisabled)
        {
            throw new InvalidOperationException(
                "AntiforgeryHandler requires a direct HttpClientHandler or SocketsHttpHandler with AllowAutoRedirect set to false.");
        }
    }

    private static bool HasSameOrigin(Uri first, Uri second) =>
        Uri.Compare(first, second, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

    private sealed record AntiforgeryTokenResponse(
        [property: JsonPropertyName("requestToken")] string RequestToken);
}

/// <summary>Configures how the client fetches and sends antiforgery tokens.</summary>
public sealed class OdinAntiforgeryClientOptions
{
    /// <summary>The server address used to resolve a relative token endpoint.</summary>
    public Uri? ServerBaseAddress { get; set; }

    /// <summary>The relative path or absolute URL of the token endpoint.</summary>
    public string TokenEndpoint { get; set; } = "/antiforgery/token";

    /// <summary>The request header used to send the antiforgery token.</summary>
    public string RequestTokenHeader { get; set; } = "RequestVerificationToken";
}
