using System.Runtime.Versioning;
using Odin.AspNetCore.Antiforgery;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers and creates Odin antiforgery HTTP clients.</summary>
public static class OdinAntiforgeryHttpClientExtensions
{
    /// <summary>
    /// Registers a named client with one server address for writes and token requests.
    /// Browsers supply their own cookies. Native consumers that need a managed cookie jar
    /// should use <see cref="CreateOdinAntiforgerySessionClient"/> instead.
    /// </summary>
    public static IHttpClientBuilder AddOdinAntiforgeryClient(
        this IServiceCollection services,
        string name,
        Uri serverBaseAddress,
        Action<OdinAntiforgeryClientOptions>? configure = null)
    {
        ValidateServerAddress(serverBaseAddress);

        return services.AddHttpClient(name, client => client.BaseAddress = serverBaseAddress)
            .ConfigurePrimaryHttpMessageHandler(() => CreateHandler(serverBaseAddress, configure, useSessionCookies: false));
    }

    /// <summary>
    /// Creates a native client with a cookie jar owned by one authenticated session.
    /// Reuse it within that session and dispose it when the session ends.
    /// </summary>
    [UnsupportedOSPlatform("browser")]
    public static HttpClient CreateOdinAntiforgerySessionClient(
        Uri serverBaseAddress,
        Action<OdinAntiforgeryClientOptions>? configure = null)
    {
        if (OperatingSystem.IsBrowser())
        {
            throw new PlatformNotSupportedException("Browser cookies are managed by the browser. Use AddOdinAntiforgeryClient instead.");
        }

        ValidateServerAddress(serverBaseAddress);
        return new HttpClient(CreateHandler(serverBaseAddress, configure, useSessionCookies: true))
        {
            BaseAddress = serverBaseAddress
        };
    }

    private static AntiforgeryHandler CreateHandler(
        Uri serverBaseAddress, Action<OdinAntiforgeryClientOptions>? configure, bool useSessionCookies)
    {
        OdinAntiforgeryClientOptions options = new();
        configure?.Invoke(options);
        options.ServerBaseAddress = serverBaseAddress;

        HttpClientHandler transport = new() { AllowAutoRedirect = false };
        if (!OperatingSystem.IsBrowser())
        {
            // IHttpClientFactory pools the transport. Its cookie jar must not hold user state.
            transport.UseCookies = useSessionCookies;
        }

        return new AntiforgeryHandler(options) { InnerHandler = transport };
    }

    private static void ValidateServerAddress(Uri serverBaseAddress)
    {
        ArgumentNullException.ThrowIfNull(serverBaseAddress);
        if (!serverBaseAddress.IsAbsoluteUri || serverBaseAddress.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException("The server address must be an absolute HTTP or HTTPS URI.", nameof(serverBaseAddress));
        }
    }
}
