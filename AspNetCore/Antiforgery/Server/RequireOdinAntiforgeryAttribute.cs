namespace Odin.AspNetCore.Antiforgery;

/// <summary>Marks a routed endpoint for Odin antiforgery validation.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireOdinAntiforgeryAttribute : Attribute
{
}
