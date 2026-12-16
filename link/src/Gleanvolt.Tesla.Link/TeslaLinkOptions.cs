namespace Gleanvolt.Tesla.Link;

/// <summary>What carries the link to the car.</summary>
public enum TeslaBackend { None, Proxy, EspHome }

/// <summary>The link's settings, as the owner entered them.</summary>
public sealed record TeslaLinkOptions(
    TeslaBackend Backend,
    Uri? ProxyUrl,
    string? Vin,
    Uri? EspHomeUrl,
    string? EspHomeUser,
    string? EspHomePassword);
