namespace Maranatha.Api.Contracts;

/// <summary>What answers at the API's root.</summary>
public sealed record ServiceInfo(string Service, string Status, string Health);
