# Odin.AspNetCore.Antiforgery

`Odin.AspNetCore.Antiforgery.Server` validates antiforgery tokens for ASP.NET Core endpoints.
`Odin.AspNetCore.Antiforgery.Client` fetches and sends tokens through a protected HTTP client.
Applications using Razor forms can install the server package alone.

## Server setup

Register ASP.NET Core antiforgery services and add Odin after routing,
authentication, and authorization. Apply `[RequireOdinAntiforgery]` from
`Odin.AspNetCore.Antiforgery` to the actions or controllers that need protection.
For applications that select endpoints by path, configure
`OdinAntiforgeryOptions.Paths` or `PathPrefixes`.

```csharp
builder.Services.AddAntiforgery();

// Configure the application's own authentication and authorization.
WebApplication app = builder.Build();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseOdinAntiforgery();

// Map this route when a client needs to request a token over HTTP.
app.MapOdinAntiforgeryToken();
```

The default `GET /antiforgery/token` endpoint sets the antiforgery cookie and
returns `formFieldName` and `requestToken`. Token issuance and protected writes
require an authenticated user by default.

## Client setup

Use the named registration for a browser client, which uses the browser's cookie
store. Native callers that need an automatic cookie jar can create one dedicated
client per authenticated session and dispose it when the session ends. Named
native clients leave cookie storage to their caller.

```csharp
builder.Services.AddOdinAntiforgeryClient("Portal", serverAddress);

using HttpClient sessionClient =
    OdinAntiforgeryHttpClientExtensions.CreateOdinAntiforgerySessionClient(serverAddress);
```

Use the same token path and header name on the client and server if you override
the defaults. The default header is `RequestVerificationToken`. The client
fetches a fresh token before each protected write, requires the write and token
endpoint to share an origin, disables redirects, and returns failures to the
caller without replaying the write.
