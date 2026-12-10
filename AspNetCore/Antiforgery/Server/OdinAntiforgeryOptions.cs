namespace Odin.AspNetCore.Antiforgery;

/// <summary>Configures which requests are protected and how tokens are issued.</summary>
public sealed class OdinAntiforgeryOptions
{
    /// <summary>Path prefixes whose state-changing requests require validation.</summary>
    public IList<string> PathPrefixes { get; set; } = [];

    /// <summary>Exact paths whose state-changing requests require validation.</summary>
    public IList<string> Paths { get; set; } = [];

    /// <summary>Requires an authenticated principal for token issuance and protected requests.</summary>
    public bool RequireAuthenticatedUser { get; set; } = true;

    /// <summary>The route on which the server issues antiforgery tokens.</summary>
    public string TokenEndpoint { get; set; } = "/antiforgery/token";
}
