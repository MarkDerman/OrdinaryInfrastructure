namespace Odin.AspNetCore.Antiforgery;

internal static class AntiforgeryHttpMethods
{
    public static bool RequiresValidation(string method) =>
        !string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(method, "TRACE", StringComparison.OrdinalIgnoreCase);
}
