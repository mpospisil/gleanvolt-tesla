using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Gleanvolt.Tesla.Link;

/// <summary>
/// The car through an ESP32 running ESPHome with yoziru/esphome-tesla-ble (<c>esphome/tesla-ble-gleanvolt.yaml</c>), over
/// ESPHome's <c>web_server</c> REST API. Reads return what the ESP32 last heard from the car, only while its Bluetooth
/// connection to the car is up, and never wake it. A command is
/// confirmed by reading its entity back every half second until it shows the new value; the caller's token bounds the wait.
/// </summary>
internal sealed class EspHomeLink(HttpClient http, TeslaLinkOptions options, TimeProvider time) : ITeslaLink
{
    private const double KmPerMile = 1.609344;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    public async Task<TeslaChargeState> ReadAsync(CancellationToken ct)
    {
        // Out of Bluetooth reach, every entity keeps the last value the ESP32 heard, so a stale reading would look current.
        // The BLE client's signal sensor is the one that tells: NaN once the connection closes, no state before the first.
        if (await ReadNumberAsync("sensor", EspHomeEntities.BleSignal, ct) is null)
        {
            throw new TeslaLinkException(TeslaLinkFailure.Unreachable, "The ESP32 has lost the car.");
        }

        if (await ReadSwitchAsync("binary_sensor", EspHomeEntities.Asleep, ct))
        {
            return new TeslaChargeState(Asleep: true);
        }

        // Off is also what the ESP32 shows before it has heard from the car. The charging text tells the two apart: the
        // component always publishes a word, and ESPHome sends a text sensor without a state as an empty value.
        var charging = await ReadTextAsync("text_sensor", EspHomeEntities.ChargingState, ct);
        if (charging.Length == 0)
        {
            throw new TeslaLinkException(TeslaLinkFailure.Unreachable, "The ESP32 has not heard from the car yet.");
        }

        var battery = await ReadNumberAsync("sensor", EspHomeEntities.Battery, ct);
        var limit = await ReadNumberAsync("number", EspHomeEntities.ChargingLimit, ct);
        var amps = await ReadNumberAsync("number", EspHomeEntities.ChargingAmps, ct);
        var miles = await ReadNumberAsync("sensor", EspHomeEntities.Range, ct);

        return new TeslaChargeState(
            Asleep: false,
            BatteryPercent: battery,
            ChargeLimitPercent: (int?)limit,
            Charging: MapState(charging),
            ChargeAmps: (int?)amps,
            RangeKm: miles is { } m ? Math.Round(m * KmPerMile, 1) : null);
    }

    public async Task WakeAsync(CancellationToken ct)
    {
        // Always pressed: before its first answer from the car the ESP32 reports Asleep as off.
        await PostAsync("button", EspHomeEntities.Wake, "press", ct);
        await WaitUntilAsync("the car to wake", async () => !await ReadSwitchAsync("binary_sensor", EspHomeEntities.Asleep, ct), ct);
    }

    public async Task StartChargingAsync(CancellationToken ct)
    {
        if (await ReadSwitchAsync("switch", EspHomeEntities.ChargerSwitch, ct)
            || MapState(await ReadTextAsync("text_sensor", EspHomeEntities.ChargingState, ct)) == TeslaChargingState.Complete)
        {
            return;
        }

        await PostAsync("switch", EspHomeEntities.ChargerSwitch, "turn_on", ct);
        await WaitUntilAsync("charging to start", () => ReadSwitchAsync("switch", EspHomeEntities.ChargerSwitch, ct), ct);
    }

    public async Task StopChargingAsync(CancellationToken ct)
    {
        if (!await ReadSwitchAsync("switch", EspHomeEntities.ChargerSwitch, ct))
        {
            return;
        }

        await PostAsync("switch", EspHomeEntities.ChargerSwitch, "turn_off", ct);
        await WaitUntilAsync("charging to stop", async () => !await ReadSwitchAsync("switch", EspHomeEntities.ChargerSwitch, ct), ct);
    }

    public async Task SetChargingAmpsAsync(int amps, CancellationToken ct)
    {
        async Task<bool> IsSet() => await ReadNumberAsync("number", EspHomeEntities.ChargingAmps, ct) == amps;

        if (await IsSet())
        {
            return;
        }

        await PostAsync("number", EspHomeEntities.ChargingAmps, "set?value=" + amps.ToString(CultureInfo.InvariantCulture), ct);
        await WaitUntilAsync($"the charging current to read {amps} A", IsSet, ct);
    }

    public async Task<TeslaLinkCheck> CheckAsync(CancellationToken ct)
    {
        try
        {
            var (status, text) = await SendAsync(HttpMethod.Get, EspHomeEntities.Path("text_sensor", EspHomeEntities.Version), ct);
            if (status != HttpStatusCode.OK)
            {
                return new TeslaLinkCheck(false, null, $"The ESP32 answered {(int)status}.");
            }

            string? version = null;
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("value", out var v)
                    && v.ValueKind == JsonValueKind.String)
                {
                    version = v.GetString();
                }
            }
            catch (JsonException)
            {
                // An ESP32 that answers but not with JSON is still there; the version is just unknown.
            }

            return new TeslaLinkCheck(true, version, null);
        }
        catch (TeslaLinkException error)
        {
            return new TeslaLinkCheck(false, null, error.Message);
        }
    }

    /// <summary>Reads a switch or binary sensor, which must be a clear on or off.</summary>
    private async Task<bool> ReadSwitchAsync(string domain, string name, CancellationToken ct)
    {
        using var doc = await GetAsync(domain, name, ct);
        return Value(doc, domain, name) switch
        {
            { ValueKind: JsonValueKind.True } => true,
            { ValueKind: JsonValueKind.False } => false,
            _ => throw Malformed(domain, name, "not on or off"),
        };
    }

    /// <summary>Reads a sensor (a float, null before its first state) or a number (the value as text, "NaN" before it).</summary>
    private async Task<double?> ReadNumberAsync(string domain, string name, CancellationToken ct)
    {
        using var doc = await GetAsync(domain, name, ct);
        var value = Value(doc, domain, name);
        double? number = value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            JsonValueKind.Null => null,
            _ => throw Malformed(domain, name, "not a number"),
        };

        return number is { } n && double.IsFinite(n) ? n : null;
    }

    private async Task<string> ReadTextAsync(string domain, string name, CancellationToken ct)
    {
        using var doc = await GetAsync(domain, name, ct);
        var value = Value(doc, domain, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString()! : throw Malformed(domain, name, "not text");
    }

    private static JsonElement Value(JsonDocument doc, string domain, string name) =>
        doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("value", out var value)
            ? value
            : throw Malformed(domain, name, "no value");

    private static TeslaLinkException Malformed(string domain, string name, string what) =>
        new(TeslaLinkFailure.Rejected, $"The ESP32's {domain} '{name}' answered {what}.");

    /// <summary>Reads an entity's JSON; the caller disposes it.</summary>
    private async Task<JsonDocument> GetAsync(string domain, string name, CancellationToken ct)
    {
        var (status, text) = await SendAsync(HttpMethod.Get, EspHomeEntities.Path(domain, name), ct);
        EnsureSuccess(status, text, domain, name);
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw new TeslaLinkException(TeslaLinkFailure.Rejected, $"The ESP32's {domain} '{name}' answered something not JSON: {Truncate(text)}");
        }
    }

    private async Task PostAsync(string domain, string name, string action, CancellationToken ct)
    {
        var (status, text) = await SendAsync(HttpMethod.Post, $"{EspHomeEntities.Path(domain, name)}/{action}", ct);
        EnsureSuccess(status, text, domain, name);
    }

    private static void EnsureSuccess(HttpStatusCode status, string text, string domain, string name)
    {
        if (status == HttpStatusCode.NotFound)
        {
            throw new TeslaLinkException(TeslaLinkFailure.Rejected, $"The ESP32 has no {domain} '{name}'. Is it running tesla-ble-gleanvolt.yaml?");
        }

        if ((int)status is < 200 or > 299)
        {
            var detail = string.IsNullOrWhiteSpace(text) ? status.ToString() : Truncate(text.Trim());
            throw new TeslaLinkException(TeslaLinkFailure.Rejected, $"The ESP32 refused {domain} '{name}': {detail} (HTTP {(int)status}).");
        }
    }

    /// <summary>Waits a poll interval, then checks, until the check holds; the caller's token ending is TimedOut.</summary>
    private async Task WaitUntilAsync(string what, Func<Task<bool>> check, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                await Task.Delay(PollInterval, time, ct);
            }
            catch (OperationCanceledException error)
            {
                throw new TeslaLinkException(TeslaLinkFailure.TimedOut, $"The ESP32 did not show {what} in time.", error);
            }

            if (await check())
            {
                return;
            }
        }
    }

    /// <summary>Sends one request and returns its status and body. 401 is Refused; no answer is Unreachable or TimedOut.</summary>
    private async Task<(HttpStatusCode Status, string Text)> SendAsync(HttpMethod method, string path, CancellationToken ct)
    {
        if (options.EspHomeUrl is null)
        {
            throw new TeslaLinkException(TeslaLinkFailure.NotSetUp, "The ESP32's address is not set.");
        }

        using var request = new HttpRequestMessage(method, new Uri(options.EspHomeUrl.AbsoluteUri.TrimEnd('/') + path));
        if (options.EspHomeUser is { } user)
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{options.EspHomePassword}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }

        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new TeslaLinkException(TeslaLinkFailure.Refused, "The ESP32 refused the user or password: check the ESP32's web password.");
            }

            return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }
        catch (HttpRequestException error)
        {
            throw new TeslaLinkException(TeslaLinkFailure.Unreachable, $"The ESP32 at {options.EspHomeUrl} cannot be reached: {error.Message}", error);
        }
        catch (OperationCanceledException error)
        {
            throw new TeslaLinkException(TeslaLinkFailure.TimedOut, "The ESP32 did not answer in time.", error);
        }
    }

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200] + "...";

    private static TeslaChargingState MapState(string text) => text switch
    {
        "Disconnected" => TeslaChargingState.Disconnected,
        "Stopped" or "No Power" => TeslaChargingState.Stopped,
        "Starting" or "Calibrating" => TeslaChargingState.Starting,
        "Charging" => TeslaChargingState.Charging,
        "Complete" => TeslaChargingState.Complete,
        _ => TeslaChargingState.Unknown,
    };
}
