using Gleanvolt.Plugins;

namespace Gleanvolt.Tesla.Link;

/// <summary>
/// Builds the link from the plugin's settings (<c>Backend</c>, <c>ProxyUrl</c>, <c>Vin</c>, <c>EspHomeUrl</c>,
/// <c>EspHomeUser</c>, <c>EspHomePassword</c>), each read with <c>settings.Get(name)</c>: what the page saved, else the
/// configuration. The password is read like the others: PluginSettings keeps every saved setting in the same store
/// (files readable only by the plugin's user on Linux, DPAPI on Windows) and nothing here treats it apart. Values are trimmed,
/// except the password, which this class passes on as the SDK gives it (SDK 1.5.0's saved settings trim it already).
/// Read on every call, so a change on the page applies at once.
/// </summary>
public sealed class TeslaLinkFactory(PluginSettings settings, IHttpClientFactory http, string section, TimeProvider time)
{
    /// <summary>The name of the HTTP client for TeslaBleHttpProxy.</summary>
    public const string ProxyClientName = "tesla-proxy";

    /// <summary>The name of the HTTP client for the ESPHome device.</summary>
    public const string EspHomeClientName = "tesla-esphome";

    /// <summary>The plugin's configuration section the settings come from.</summary>
    public string Section { get; } = section;

    /// <summary>The settings as they are now.</summary>
    public TeslaLinkOptions Options => new(
        Backend: Read("backend")?.ToLowerInvariant() switch
        {
            "proxy" => TeslaBackend.Proxy,
            "esphome" => TeslaBackend.EspHome,
            _ => TeslaBackend.None,
        },
        ProxyUrl: ReadUri("proxyUrl"),
        Vin: Read("vin"),
        EspHomeUrl: ReadUri("espHomeUrl"),
        EspHomeUser: Read("espHomeUser"),
        EspHomePassword: settings.Get("espHomePassword").Current is { Length: > 0 } password ? password : null);

    /// <summary>The link for the backend chosen now.</summary>
    public ITeslaLink Create()
    {
        var options = Options;
        return options.Backend switch
        {
            TeslaBackend.Proxy => new ProxyLink(http.CreateClient(ProxyClientName), options),
            TeslaBackend.EspHome => new EspHomeLink(http.CreateClient(EspHomeClientName), options, time),
            _ => new NotSetUpLink(),
        };
    }

    private string? Read(string name) => settings.Get(name).Current is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private Uri? ReadUri(string name) => Read(name) is { } text && Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri : null;
}
