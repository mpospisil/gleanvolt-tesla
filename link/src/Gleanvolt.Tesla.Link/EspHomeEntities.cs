namespace Gleanvolt.Tesla.Link;

/// <summary>
/// The ESP32's entities the link uses, by the names yoziru/esphome-tesla-ble gives them at commit
/// <see cref="ComponentCommit"/> (its <c>components/tesla_ble_vehicle/__init__.py</c>; <see cref="Version"/> comes from its
/// <c>packages/common.yml</c>, <see cref="BleSignal"/> from its <c>packages/client.yml</c>). The component names its entities itself, so <c>esphome/tesla-ble-gleanvolt.yaml</c> pins the
/// same commit and lists these names, and a test checks the two agree.
/// </summary>
/// <remarks>
/// ESPHome's <c>web_server</c> REST API addresses an entity by its <b>name</b>, not its object id (ESPHome 2026.12.0,
/// <c>web_server.cpp</c>: <c>UrlMatch::match_entity</c> compares the name; https://esphome.io/web-api/). The path is
/// <c>/&lt;domain&gt;/&lt;name&gt;</c>, the name percent-escaped (the server decodes it).
/// </remarks>
internal static class EspHomeEntities
{
    /// <summary>The component's commit these names were read from.</summary>
    public const string ComponentCommit = "9088f19b70cdc2174bfbc8e863e4aba7d00c0845";

    /// <summary>
    /// sensor: the Bluetooth signal (RSSI) of the connection to the car, from the repository's <c>packages/client.yml</c>
    /// (ESPHome's <c>ble_client</c> rssi sensor). ESPHome publishes NaN when the connection closes, and it has no state
    /// before the first: the only entity at the pinned commit that says the ESP32 has lost the car (the component itself
    /// keeps every value it last heard).
    /// </summary>
    public const string BleSignal = "BLE Signal";

    /// <summary>binary_sensor: the car sleeps.</summary>
    public const string Asleep = "Asleep";

    /// <summary>sensor: the battery level, percent.</summary>
    public const string Battery = "Battery";

    /// <summary>sensor: the range, in miles.</summary>
    public const string Range = "Range";

    /// <summary>text_sensor: the charging state as text (Disconnected, No Power, Starting, Charging, Complete, Stopped, Calibrating, Unknown).</summary>
    public const string ChargingState = "Charging";

    /// <summary>number: the charging current the car is set to, amps. Read and set.</summary>
    public const string ChargingAmps = "Charging Amps";

    /// <summary>number: the charge limit, percent.</summary>
    public const string ChargingLimit = "Charging Limit";

    /// <summary>switch: charging on or off, synced from the car's charging state.</summary>
    public const string ChargerSwitch = "Charger";

    /// <summary>button: wakes the car.</summary>
    public const string Wake = "Wake up";

    /// <summary>text_sensor: the ESPHome version the device runs.</summary>
    public const string Version = "Version";

    /// <summary>The <c>web_server</c> REST path of an entity, e.g. <c>/number/Charging%20Amps</c>.</summary>
    public static string Path(string domain, string entity) => $"/{domain}/{Uri.EscapeDataString(entity)}";
}
